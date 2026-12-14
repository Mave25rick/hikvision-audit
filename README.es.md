# Hikvision Audit (VideoRetention Pro)

> Read this documentation in English: [README.md](README.md)

Herramienta de escritorio en C# / WPF (.NET 10) y servicio en segundo plano para auditar grabadores Hikvision (NVR, DVR y HVR) a través del protocolo ISAPI.

Este proyecto nació de una necesidad operativa real al administrar decenas de grabadores distribuidos en distintas sucursales: revisar equipo por equipo mediante navegador web o iVMS-4200 no escala, consume horas de trabajo manual y suele arrojar lecturas engañosas cuando un disco presenta huecos de grabación, cuando el reloj del grabador está desfasado o cuando alguien crea cuentas locales sin autorización.

---

## Qué hace actualmente el sistema (alcance real implementado)

### 1. Cálculo y verificación de días reales de grabación
No se limita a pedir la fecha más antigua reportada por el grabador, sino que cruza varias validaciones sobre `ISAPI/ContentMgmt/search` para evitar falsos positivos frecuentes en distintos firmwares Hikvision:
- **Sincronización con el reloj del equipo (`/ISAPI/System/time`):** toma como referencia la hora interna del propio NVR/DVR para no distorsionar cálculos por diferencia de huso horario y advierte cuando el reloj del grabador tiene un desfase mayor a 24 horas respecto al servidor.
- **Filtro contra recorte artificial (*clamping* de 365 días):** ciertos firmwares DVR (como `V4.21.x`) devuelven como fecha inicial exactamente el borde inferior consultado cuando se pide un rango amplio. El motor detecta esa respuesta anómala y localiza mediante bisección el inicio real del ciclo grabado.
- **Descarte de clips huérfanos o bloqueados:** si un disco conserva un clip aislado de hace meses seguido de un vacío prolongado (14 días o más sin video) antes del ciclo continuo actual de sobrescritura, el cálculo reporta el ciclo activo real y no una retención inflada.
- **Diferenciación entre cámara caída y puerto físico vacío:** antes de omitir un canal sin señal actual (`NO VIDEO`), comprueba si existen grabaciones previas en disco, historial en inventario, nombre configurado o cámara IP asignada, evitando ocultar cámaras desconectadas que sí deben auditarse.
- **Tres modos de inspección de continuidad** (en ventanas configurables de 1 a 60 meses):
  - *Rápido*: localiza primer y último clip del ciclo activo.
  - *Continuidad Inteligente*: evalúa los últimos 7 días de forma individual más puntos proporcionales distribuidos en la totalidad del rango histórico.
  - *Auditoría Profunda*: verifica presencia de video día por día.

### 2. Flujo de revisión técnica y reportes consolidados
- Cada análisis ejecutado ingresa primero a una bandeja de revisión donde el operador puede inspeccionar canal por canal, corregir observaciones o descartar lecturas antes de aprobar la corrida.
- Los análisis aprobados se agrupan en reportes consolidados por período y se exportan a Excel (`.xlsx`) con hoja de resumen por tienda y detalle por cámara (incluyendo fecha y hora separadas tanto para el primer clip como para el último clip).

### 3. Inventario de hardware y estado S.M.A.R.T.
- Consulta centralizada de modelo, versión de firmware, número de serie y dirección MAC de cada grabador, manteniendo trazabilidad cuando un equipo es reemplazado en una sucursal.
- Listado unificado (por tienda o vista completa de toda la red) de cámaras IP y analógicas con estado de señal en vivo.
- Lectura de unidades de almacenamiento y atributos S.M.A.R.T. por bahía (`PowerOnHours` / tiempo de uso acumulado, modelo, serie, capacidad y estado), generando alertas preventivas cuando un disco supera las 35,040 horas de operación (~4 años encendido) o reporta estado degradado.

### 4. Gobernanza de cuentas de usuario NVR y servicio forense 24/7
- **Auditoría de cuentas configuradas:** extrae usuarios y permisos efectivos por cámara (`ISAPI/Security/users` y `userPermission`), clasificando cuentas homologadas en lista blanca frente a usuarios temporales o no reconocidos.
- **Compatibilidad multi-firmware:** soporta esquemas `ISAPI ver20`, `ver10` (incluyendo clonación de plantillas nativas en DVRs TurboHD de 16/32 ranuras preasignadas y niveles de usuario en minúsculas) y búsquedas de eventos sobre `log.hikvision.com` y `log.std-cgi.com` (equipos `V3.3.x` y `V3.4.x`).
- **Operaciones individuales y masivas:** creación de cuentas con permisos granulares por canal (`Vista en vivo`, `Reproducción`, `Búsqueda de logs`), homologación y eliminación remota en lote con generación automática de bitácora CSV por operación.
- **Separación estricta de fechas forenses:** distingue en interfaz y reportes entre la fecha real de creación en el grabador (`Creación en NVR`, obtenida únicamente de eventos `remoteCfgPara` / `localCfgPara`) y la fecha en que el sistema descubrió la cuenta (`Detectado Auditoría`), sin mezclar inicios de sesión rutinarios como falsas fechas de alta.
- **Servicio autónomo `VideoRetentionPro.AuditWorker`:** proceso independiente preparado para ejecutarse como Servicio de Windows 24/7 que monitorea sesiones activas y cambios de cuentas en segundo plano.

---

## Limitaciones actuales y hacia dónde puede llegar el proyecto

El sistema resuelve bien la operación diaria sobre redes Hikvision en entornos Windows, pero tiene límites concretos donde la colaboración de otros desarrolladores y administradores de CCTV puede llevarlo mucho más lejos:

1. **Limitación propia del firmware Hikvision en altas de usuarios:** los grabadores Hikvision no guardan fecha de creación en la ficha del usuario (`/ISAPI/Security/users`); solo registran el evento `CfgPara` en una memoria circular interna de ~2,000 eventos y sin incluir el nombre del usuario afectado. Si el servicio `AuditWorker` no está corriendo y el buffer circular del grabador ya rotó, la fecha original de creación ya no existe en el dispositivo.
2. **Soporte multimarca (Dahua / ONVIF / Uniview):** hoy toda la capa `Infrastructure/Hikvision` habla exclusivamente ISAPI XML. Abstraer los contratos de búsqueda de grabaciones, inventario y usuarios permitiría sumar adaptadores para Dahua HTTP API y perfiles estándar ONVIF (Profile S / Profile G).
3. **Independencia de motor de base de datos y plataforma para el Worker:** actualmente la persistencia usa SQL Server (EF Core) y las contraseñas de los grabadores se cifran con Windows DPAPI (`CryptoHelper`). Añadir proveedores opcionales para PostgreSQL / SQLite y un esquema de cifrado basado en clave maestra o almacén externo permitiría correr el `AuditWorker` en Linux / Docker separado de la estación WPF.
4. **Canales de notificación externa:** integrar alertas salientes (Webhook, correo SMTP, Telegram o Microsoft Teams) cuando el `AuditWorker` detecte una cuenta no autorizada en un grabador, un disco con fallo S.M.A.R.T. o una caída de retención por debajo del umbral objetivo.
5. **Pruebas en más familias de hardware:** ampliar casos de prueba con capturas XML reales de series Hikvision DeepinMind, AcuSense `V5.x`, serie I/M y grabadores híbridos antiguos.

---

## Estructura de la solución

- `VideoRetentionPro/`: Aplicación principal de escritorio en WPF (`.NET 10`) organizada por capas (`Domain`, `Application`, `Infrastructure`, `Presentation`).
- `VideoRetentionPro.AuditWorker/`: Servicio Worker autónomo (`.NET 10`) para monitoreo continuo de sesiones y detección forense 24/7, compatible con ejecución en consola o como Servicio de Windows.
- `VideoRetentionPro.Tests/`: Suite de 202 pruebas unitarias y de integración en memoria (xUnit, Moq, FluentAssertions) que validan parsers ISAPI, bisección de retención, continuidad, cifrado DPAPI, exportación Excel y reglas forenses de usuarios.

---

## Requisitos e instalación

No se requiere ningún instalador externo de terceros; el proyecto se compila y despliega directamente con las herramientas estándar de .NET.

### Requisitos previos
- **Sistema Operativo:** Windows 10 / 11 o Windows Server 2019+ (x64).
- **SDK / Runtime:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) para compilar (o `.NET 10 Desktop Runtime` si se ejecuta una compilación no autocontenida).
- **Base de Datos:** Microsoft SQL Server (Express, Developer o Standard, local o en red).

### 1. Clonar y compilar
```powershell
git clone https://github.com/Mave25rick/hikvision-audit.git
cd hikvision-audit
dotnet build -c Release
```

### 2. Configurar la conexión a SQL Server
Por defecto, tanto la aplicación WPF como el `AuditWorker` leen la cadena de conexión desde `appsettings.json`:
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost;Database=HkDB;Trusted_Connection=True;TrustServerCertificate=True"
  }
}
```
- Al iniciar por primera vez, si la instancia configurada es accesible, Entity Framework Core crea la base de datos y aplica todas las migraciones automáticamente.
- Si la aplicación de escritorio no logra conectarse con la cadena por defecto al arrancar, abrirá una ventana de configuración de base de datos para ingresar el servidor, tipo de autenticación (Windows o SQL) y probar la conexión.

### 3. Ejecutar la aplicación de escritorio
```powershell
dotnet run --project VideoRetentionPro -c Release
```

### 4. Generar un ejecutable portable autocontenido (opcional)
Si deseas copiar la aplicación a otra estación Windows sin instalar el SDK:
```powershell
dotnet publish VideoRetentionPro/VideoRetentionPro.csproj -c Release -r win-x64 --self-contained true -o ./publish/app
```
El binario resultante quedará en `./publish/app/VideoRetentionPro.exe`. *(Nota: como las contraseñas de los grabadores se protegen con Windows DPAPI local en la máquina donde se registran, el alta de credenciales debe realizarse en el equipo donde operará la aplicación).*

### 5. Instalar el servicio forense 24/7 como Servicio de Windows (opcional)
Para mantener activa la captura continua de sesiones y detección de cuentas temporales aunque la interfaz gráfica esté cerrada:
```powershell
dotnet publish VideoRetentionPro.AuditWorker/VideoRetentionPro.AuditWorker.csproj -c Release -r win-x64 --self-contained true -o C:\Servicios\HikvisionAuditWorker

# Ejecutar en PowerShell como Administrador:
sc.exe create "VideoRetentionAuditService" binPath= "C:\Servicios\HikvisionAuditWorker\VideoRetentionPro.AuditWorker.exe" start= auto
sc.exe start "VideoRetentionAuditService"
```
Asegúrate de que `C:\Servicios\HikvisionAuditWorker\appsettings.json` apunte a la misma base de datos SQL Server que la aplicación principal en ese servidor.

### 6. Ejecutar las pruebas automatizadas
```powershell
dotnet test -c Release
```

---

## Cómo contribuir

Toda mejora es bienvenida, especialmente en soporte de nuevos firmwares, adaptadores para otras marcas de grabadores, pruebas unitarias o mejoras de arquitectura:

1. Haz un *fork* del repositorio y crea una rama descriptiva (`feature/soporte-onvif`, `fix/parser-smart-v5`, etc.).
2. Si reportas un fallo de lectura sobre un modelo específico de NVR/DVR Hikvision, adjunta en el *Issue* el modelo del equipo, versión de firmware y un fragmento del XML devuelto por el endpoint ISAPI habiendo reemplazado previamente números de serie, usuarios e IPs reales.
3. Verifica que toda la suite pase (`dotnet test -c Release`) antes de abrir un *Pull Request*.

---

## Aviso operativo y licencia

Esta herramienta consulta únicamente metadatos de grabación, estado de hardware y configuración de usuarios vía HTTP/ISAPI; no descarga, retransmite ni almacena respaldos de video. La integridad física de los discos y grabaciones depende exclusivamente de los equipos NVR/DVR administrados.

Distribuido bajo la licencia **GNU General Public License v3.0 (GPL-3.0)**. Consulta el archivo [LICENSE](LICENSE) para ver el texto completo.
