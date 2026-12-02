// Mirrors the C# DTOs in SlotSync.Application. Enums arrive as strings (JsonStringEnumConverter).
export type BookingStatus = 'Pending' | 'Confirmed' | 'Cancelled' | 'Completed'
export type PaymentStatus = 'Pending' | 'Succeeded' | 'Failed' | 'Refunded'
export type DayOfWeek = 'Sunday' | 'Monday' | 'Tuesday' | 'Wednesday' | 'Thursday' | 'Friday' | 'Saturday'

export interface Paged<T> { items: T[]; page: number; pageSize: number; totalCount: number; totalPages: number }

export interface User { id: string; fullName: string; email: string; isActive: boolean; createdAtUtc: string; roles: string[]; warehouseIds: number[] }
// The signed-in user: roles plus the effective permission codes the menu and guards use.
export interface Me extends User { permissions: string[] }
export interface AuthResponse { accessToken: string; expiresAtUtc: string; user: Me }
export interface Permission { code: string; module: string; description: string }
export interface RoleInfo { id: number; name: string; description: string | null; isSystem: boolean; userCount: number; permissions: string[] }

export interface City { id: number; name: string; country: string; timeZoneId: string; locationCount: number; spaceCount: number }
export interface Category { id: number; name: string }
export interface Location {
  id: number; name: string; address: string; description: string | null; cityId: number; cityName: string
  timeZoneId: string; hostId: string; hostName: string; isActive: boolean; spaceCount: number
}

export interface ResourceListItem {
  id: number; name: string; category: string; capacity: number; hourlyRateMinor: number; currency: string
  locationId: number; locationName: string; cityName: string; imageUrl: string | null; amenities: string | null; isActive: boolean
}
export interface Policy {
  bufferMinutes: number; minDurationMinutes: number; maxDurationMinutes: number; maxAdvanceDays: number; freeCancellationHours: number
}
export interface AvailabilityRule { dayOfWeek: DayOfWeek; openTime: string; closeTime: string }
export interface ResourceDetail {
  id: number; name: string; description: string | null; categoryId: number; category: string; capacity: number
  hourlyRateMinor: number; currency: string; amenities: string | null; imageUrl: string | null; isActive: boolean
  locationId: number; locationName: string; address: string; cityName: string; timeZoneId: string; hostId: string; hostName: string
  policy: Policy; availabilityRules: AvailabilityRule[]
}
export interface SaveResource {
  name: string; description: string | null; locationId: number; categoryId: number; capacity: number; hourlyRateMinor: number
  amenities: string | null; imageUrl: string | null; isActive: boolean; policy: Policy; availabilityRules: AvailabilityRule[]
}

export interface Slot { startUtc: string; endUtc: string }
export interface ResourceSlots {
  resourceId: number; name: string; category: string; capacity: number; hourlyRateMinor: number; currency: string
  priceForDurationMinor: number; locationName: string; cityName: string; timeZoneId: string; imageUrl: string | null
  amenities: string | null; slots: Slot[]
}
export interface DayAvailability {
  resourceId: number; date: string; timeZoneId: string; bufferMinutes: number; openWindows: Slot[]; busy: Slot[]; free: Slot[]
}
export interface BusyBlock { startUtc: string; endUtc: string; status: BookingStatus; bookingId: string | null; bookedBy: string | null; purpose: string | null }

export interface Booking {
  id: string; resourceId: number; resourceName: string; category: string; locationName: string; address: string; cityName: string
  timeZoneId: string; userId: string; userName: string; startUtc: string; endUtc: string; durationMinutes: number; attendees: number
  purpose: string | null; status: BookingStatus; amountMinor: number; currency: string; holdExpiresUtc: string | null
  freeCancellationHours: number; paymentStatus: PaymentStatus | null; refundedAmountMinor: number; createdAtUtc: string; updatedAtUtc: string
}
export interface Payment {
  id: string; bookingId: string; amountMinor: number; currency: string; status: PaymentStatus; provider: string
  providerReference: string | null; failureReason: string | null; refundedAmountMinor: number; createdAtUtc: string
}

export interface Overview {
  fromUtc: string; toUtc: string; totalBookings: number; completedOrConfirmed: number; cancelled: number; cancellationRate: number
  revenueMinor: number; bookedHours: number; activeResources: number; activeMembers: number; utilizationPercent: number
}
export interface DayCount { date: string; bookings: number; cancelled: number; revenueMinor: number }
export interface HourCount { hour: number; bookings: number }
export interface ResourceUtilization {
  resourceId: number; name: string; locationName: string; cityName: string; bookings: number; bookedHours: number
  availableHours: number; utilizationPercent: number; revenueMinor: number
}
export interface CityStats { cityName: string; bookings: number; revenueMinor: number; bookedHours: number; utilizationPercent: number }
export interface AuditLog {
  id: number; userId: string | null; userName: string | null; action: string; entityType: string; entityId: string; details: string | null; createdAtUtc: string
}

// ---------------- Warehouse module ----------------
export type UnitOfMeasure = 'Piece' | 'Kilogram' | 'Gram' | 'Litre' | 'Millilitre' | 'Box' | 'Pack' | 'Dozen' | 'Metre'
export type LocationType = 'Storage' | 'Receiving' | 'Dispatch' | 'Quarantine'

export interface ProductCategory { id: number; name: string; description: string | null; productCount: number }
export interface Product {
  id: number; sku: string; barcode: string | null; name: string; description: string | null; categoryId: number; categoryName: string
  unit: UnitOfMeasure; purchasePrice: number; sellingPrice: number; taxRatePercent: number; reorderLevel: number
  tracksExpiry: boolean; imageUrl: string | null; isActive: boolean; updatedAtUtc: string; version: string
}
export type SaveProduct = Omit<Product, 'id' | 'categoryName' | 'updatedAtUtc' | 'version'> & { version?: string }
export interface Warehouse {
  id: number; code: string; name: string; address: string; cityId: number; cityName: string; isActive: boolean
  locationCount: number; capacityUnits: number; createdAtUtc: string
}
export interface WarehouseLocation { id: number; warehouseId: number; code: string; zone: string; type: LocationType; capacityUnits: number; isActive: boolean }

// ---------------- Inventory (M4) ----------------
export type MovementType = 'Receipt' | 'Issue' | 'AdjustmentIn' | 'AdjustmentOut' | 'TransferOut' | 'TransferIn' | 'MoveOut' | 'MoveIn' | 'Reserve' | 'Release' | 'Damage' | 'CountCorrection'
export interface Balance {
  id: number; productId: number; sku: string; productName: string; unit: UnitOfMeasure; categoryName: string
  warehouseId: number; warehouseCode: string; locationId: number; locationCode: string; zone: string; locationType: LocationType
  batchNo: string; expiryDate: string | null; onHand: number; reserved: number; available: number; damaged: number
  reorderLevel: number; lastMovementUtc: string
}
export interface Movement {
  id: number; createdUtc: string; type: MovementType; productId: number; sku: string; productName: string; warehouseId: number
  warehouseCode: string; locationCode: string; batchNo: string; onHandDelta: number; reservedDelta: number; damagedDelta: number
  onHandAfter: number; unitCost: number | null; sourceType: string; sourceId: string; reference: string | null; note: string | null; userName: string | null
}
export interface DocLine {
  id: number; productId: number; sku: string; productName: string; unit: UnitOfMeasure; locationId: number; locationCode: string
  batchNo: string; quantity: number; quantity2: number | null; toLocationId: number | null; toLocationCode: string | null
}
export type AdjustmentReason = 'Damaged' | 'Lost' | 'Found' | 'Expired' | 'Correction'
export type AdjustmentStatus = 'PendingApproval' | 'Approved' | 'Rejected'
export interface Adjustment {
  id: string; number: string; warehouseId: number; warehouseCode: string; reason: AdjustmentReason; note: string | null; status: AdjustmentStatus
  requestedBy: string; requestedById: string; requestedUtc: string; decidedBy: string | null; decidedUtc: string | null; decisionNote: string | null; lines: DocLine[]
}
export type TransferStatus = 'Requested' | 'InTransit' | 'Received' | 'Cancelled'
export interface Transfer {
  id: string; number: string; fromWarehouseId: number; fromWarehouseCode: string; toWarehouseId: number; toWarehouseCode: string
  status: TransferStatus; note: string | null; createdBy: string; createdUtc: string; dispatchedUtc: string | null; receivedUtc: string | null; lines: DocLine[]
}
export type CountStatus = 'Open' | 'Posted' | 'Cancelled'
export interface StockCount {
  id: string; number: string; warehouseId: number; warehouseCode: string; zone: string | null; status: CountStatus; createdBy: string
  createdUtc: string; postedUtc: string | null; lineCount: number; countedLines: number; varianceLines: number; lines: DocLine[] | null
}

// ---------------- Inbound (M5) ----------------
export interface Supplier {
  id: number; code: string; name: string; contactName: string | null; email: string | null; phone: string | null; taxId: string | null
  address: string; city: string | null; paymentTermsDays: number; isActive: boolean; openOrders: number
}
export type PoStatus = 'Draft' | 'PendingApproval' | 'Approved' | 'PartiallyReceived' | 'Received' | 'Closed' | 'Cancelled' | 'Rejected'
export interface PoLine {
  id: number; productId: number; sku: string; productName: string; unit: UnitOfMeasure; tracksExpiry: boolean; quantityOrdered: number
  quantityReceived: number; quantityRemaining: number; unitPrice: number; taxRatePercent: number; lineSubtotal: number; lineTax: number; lineTotal: number
}
export interface PurchaseOrder {
  id: string; number: string; supplierId: number; supplierName: string; warehouseId: number; warehouseCode: string; status: PoStatus
  expectedDate: string; notes: string | null; subtotal: number; taxTotal: number; total: number; createdBy: string; createdById: string
  createdUtc: string; submittedUtc: string | null; approvedBy: string | null; approvedUtc: string | null; statusReason: string | null
  version: string; lineCount: number; lines: PoLine[] | null
}
export interface GrnLine {
  id: number; purchaseOrderLineId: number; sku: string; productName: string; locationCode: string; batchNo: string; expiryDate: string | null
  quantityShipped: number; quantityAccepted: number; quantityDamaged: number; quantityMissing: number
}
export interface GoodsReceipt {
  id: string; number: string; purchaseOrderId: string; purchaseOrderNumber: string; supplierName: string; warehouseId: number; warehouseCode: string
  supplierDeliveryNote: string | null; notes: string | null; receivedBy: string; receivedUtc: string
  totalAccepted: number; totalDamaged: number; totalMissing: number; lines: GrnLine[] | null
}
export type ShipmentStatus = 'Created' | 'Confirmed' | 'Picking' | 'Packed' | 'Dispatched' | 'InTransit' | 'OutForDelivery' | 'Delivered' | 'Exception' | 'Cancelled'
export interface ShipmentHistory { fromStatus: ShipmentStatus | null; toStatus: ShipmentStatus; note: string | null; changedBy: string | null; changedUtc: string }
export interface Shipment {
  id: string; number: string; direction: 'Inbound' | 'Outbound'; purchaseOrderId: string | null; orderNumber: string | null; counterparty: string | null
  warehouseId: number; warehouseCode: string; status: ShipmentStatus; carrier: string | null; trackingRef: string | null; expectedUtc: string
  dispatchedUtc: string | null; deliveredUtc: string | null; isLate: boolean; notes: string | null; createdUtc: string; version: string
  nextStatuses: ShipmentStatus[]; history: ShipmentHistory[] | null
}
