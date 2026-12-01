namespace SlotSync.Domain.Enums;

// Admin = platform operator, Host = owns/manages buildings & spaces, Member = books spaces.
// (Spec's Admin/Manager/Employee mapped onto a multi-tenant marketplace.)
public enum UserRole { Member = 0, Host = 1, Admin = 2 }

public enum BookingStatus { Pending = 0, Confirmed = 1, Cancelled = 2, Completed = 3 }

public enum PaymentStatus { Pending = 0, Succeeded = 1, Failed = 2, Refunded = 3 }

public enum CalendarSyncOperation { Create = 0, Update = 1, Delete = 2 }

public enum CalendarSyncStatus { Pending = 0, Succeeded = 1, Failed = 2 }
