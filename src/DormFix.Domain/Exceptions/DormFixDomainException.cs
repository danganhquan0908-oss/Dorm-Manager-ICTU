namespace DormFix.Domain.Exceptions;

/// <summary>
/// Domain-level exception representing business logic or state guard violations.
/// </summary>
public class DormFixDomainException : Exception
{
    public DormFixDomainException(string message) : base(message)
    {
    }

    public DormFixDomainException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
