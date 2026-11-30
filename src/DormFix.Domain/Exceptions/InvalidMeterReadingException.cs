namespace DormFix.Domain.Exceptions;

public sealed class InvalidMeterReadingException(string message) : DormFixDomainException(message);
