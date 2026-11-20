namespace DormFix.Domain.Exceptions;

public sealed class RoomCapacityExceededException(string message) : InvalidOperationException(message);
