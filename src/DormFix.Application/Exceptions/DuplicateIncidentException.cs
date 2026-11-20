namespace DormFix.Application.Exceptions;

public sealed class DuplicateIncidentException(string message) : InvalidOperationException(message);
