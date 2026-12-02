import { todayIn } from './format'

export interface SearchValues { cityId: string; date: string; duration: string; attendees: string; categoryId: string; from: string; to: string }

export const defaultSearch = (): SearchValues => ({
  cityId: '', date: todayIn('Asia/Kolkata', 1), duration: '60', attendees: '2', categoryId: '', from: '', to: '',
})
