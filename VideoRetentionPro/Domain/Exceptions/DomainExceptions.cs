using System;

namespace VideoRetentionPro.Domain.Exceptions;

/// <summary>
/// Excepción lanzada cuando un recurso solicitado no se encuentra en la base de datos.
/// </summary>
public class NotFoundException : Exception
{
    public NotFoundException(string message) : base(message) { }
    public NotFoundException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Excepción lanzada cuando la validación de datos falla.
/// </summary>
public class ValidationException : Exception
{
    public ValidationException(string message) : base(message) { }
    public ValidationException(string message, Exception innerException) : base(message, innerException) { }
}
