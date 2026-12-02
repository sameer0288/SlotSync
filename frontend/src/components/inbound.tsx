import type { PoStatus, ShipmentStatus } from '../api/types'
import { Badge } from './ui'

const poTone: Record<PoStatus, 'slate' | 'amber' | 'blue' | 'green' | 'red'> = {
  Draft: 'slate', PendingApproval: 'amber', Approved: 'blue', PartiallyReceived: 'blue', Received: 'green', Closed: 'slate', Cancelled: 'red', Rejected: 'red',
}
const poLabel: Record<PoStatus, string> = {
  Draft: 'Draft', PendingApproval: 'Awaiting approval', Approved: 'Approved', PartiallyReceived: 'Partially received',
  Received: 'Received', Closed: 'Closed short', Cancelled: 'Cancelled', Rejected: 'Rejected',
}
export function PoBadge({ status }: { status: PoStatus }) {
  return <Badge tone={poTone[status]}>{poLabel[status]}</Badge>
}

const shipTone: Record<ShipmentStatus, 'slate' | 'amber' | 'blue' | 'green' | 'red'> = {
  Created: 'slate', Confirmed: 'slate', Picking: 'blue', Packed: 'blue', Dispatched: 'blue', InTransit: 'blue', OutForDelivery: 'blue',
  Delivered: 'green', Exception: 'red', Cancelled: 'slate',
}
// eslint-disable-next-line react-refresh/only-export-components
export const shipLabel: Record<ShipmentStatus, string> = {
  Created: 'Created', Confirmed: 'Confirmed', Picking: 'Picking', Packed: 'Packed', Dispatched: 'Dispatched', InTransit: 'In transit',
  OutForDelivery: 'Out for delivery', Delivered: 'Delivered', Exception: 'Exception', Cancelled: 'Cancelled',
}
export function ShipmentBadge({ status, late }: { status: ShipmentStatus; late?: boolean }) {
  return (
    <span className="inline-flex gap-1">
      <Badge tone={shipTone[status]}>{shipLabel[status]}</Badge>
      {late && <Badge tone="red">Late</Badge>}
    </span>
  )
}
