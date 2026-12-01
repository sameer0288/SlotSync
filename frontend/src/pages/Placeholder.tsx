import { Link } from 'react-router-dom'
import { EmptyState } from '../components/ui'

export default function Placeholder({ title, message }: { title: string; message: string }) {
  return (
    <div className="mx-auto max-w-3xl py-10">
      <EmptyState title={title} body={message} action={<Link to="/" className="text-sm font-medium text-brand-700 hover:underline">Go home</Link>} />
    </div>
  )
}
