namespace SlotSync.Domain.Exceptions;

// Thrown when a business rule is broken (e.g. booking longer than allowed). API maps it to 400.
public class DomainException(string message) : Exception(message);

// Slot already taken / state changed underneath us. API maps it to 409.
public class ConflictException(string message) : Exception(message);

public class NotFoundException(string entity, object key) : Exception($"{entity} '{key}' was not found.");

public class ForbiddenException(string message = "You are not allowed to perform this action.") : Exception(message);
