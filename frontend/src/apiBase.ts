// API'nin kök adresi: varsayılan v2 (Java). VITE_API_BASE=/api ile derlenirse v1 (.NET) kullanılır.
const API_BASE = import.meta.env.VITE_API_BASE || '/api/v2'

/** Yönetim paneli v2'de kapalıdır (AdminV2__Enabled); yalnızca v1 ile derlenince açılır. */
export const ADMIN_PANEL = API_BASE !== '/api/v2'

/** Kodda v1 yoluyla yazılan adresi ("/api/matches") kullanılan sürümün adresine çevirir ("/api/v2/matches"). */
export const apiUrl = (path: string): string => API_BASE + path.slice('/api'.length)
