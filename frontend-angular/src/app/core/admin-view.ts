import type { MessageKey } from './i18n/messages'
import { hasPermission, PERMISSIONS, type MeResponse } from './types'

/*
 * Yönetim görünümü (adres çubuğunda #admin veya #admin/<sekme>). Router kullanılmaz; App hashchange'i dinler.
 * Her sekme yalnızca ilgili yetkisi olana görünür (Admin hepsini görür). Hiç sekmesi olmayan biri #admin açarsa maç ekranında kalır. Asıl kontrol API'dedir; bu yalnızca görünüm içindir.
 * Not: frontend-angular/src/app/core/admin-view.ts ile bu dosya birbirinin kopyasıdır, birlikte güncelleyin.
 */
export type AdminTab = 'users' | 'roles' | 'groups' | 'permissions' | 'usage' | 'accuracy' | 'kafka' | 'jobs' | 'cache' | 'matches' | 'security'

export interface AdminTabDef {
  id: AdminTab
  /** null: yetki istemez, yönetim panelini açabilen herkese görünür (ör. kendi hesabının güvenliği) */
  permission: string | null
  label: MessageKey
}

export const ADMIN_TABS: readonly AdminTabDef[] = [
  { id: 'users', permission: PERMISSIONS.usersView, label: 'admin.tab.users' },
  { id: 'roles', permission: PERMISSIONS.rolesManage, label: 'admin.tab.roles' },
  { id: 'groups', permission: PERMISSIONS.groupsManage, label: 'admin.tab.groups' },
  { id: 'permissions', permission: PERMISSIONS.permissionsManage, label: 'admin.tab.permissions' },
  { id: 'usage', permission: PERMISSIONS.aiUsageView, label: 'admin.tab.usage' },
  { id: 'accuracy', permission: PERMISSIONS.accuracyView, label: 'admin.tab.accuracy' },
  { id: 'kafka', permission: PERMISSIONS.kafkaManage, label: 'admin.tab.kafka' },
  { id: 'jobs', permission: PERMISSIONS.jobsManage, label: 'admin.tab.jobs' },
  // Önbelleği silme: tüm kullanıcılar için ortak ve geri alınamaz; üst bar yerine burada (cache.clear).
  { id: 'cache', permission: PERMISSIONS.cacheClear, label: 'admin.tab.cache' },
  { id: 'matches', permission: PERMISSIONS.matchesManage, label: 'admin.tab.matches' },
  { id: 'security', permission: null, label: 'admin.tab.security' }
]

// Maç bilgileri: "1635637", "#match/1635637" ya da tam bağlantı (…/#match/1635637) → 1635637; başka her şey → null.
export const parseFixtureId = (input: string): number | null => {
  const match = /^\s*(?:\S*#match\/)?(\d{1,10})\s*$/.exec(input)
  const id = match ? Number(match[1]) : NaN
  return Number.isInteger(id) && id > 0 ? id : null
}

export const adminHash = (tab?: AdminTab) => (tab ? `#admin/${tab}` : '#admin')

// "#admin" → sekme yok (ilk görünen sekme açılır); "#admin/roles" → roles; başka bir şey → yönetim görünümü değil.
export const parseAdminHash = (hash: string): { admin: boolean; tab: AdminTab | null } => {
  const match = /^#admin(?:\/([a-z]+))?$/.exec(hash)
  if (!match) return { admin: false, tab: null }
  const tab = ADMIN_TABS.find(x => x.id === match[1])?.id ?? null
  return { admin: true, tab }
}

// Yetkili olduğu en az bir sekme varsa panel açılır; yetki istemeyen sekmeler (Güvenlik) o zaman eklenir.
export const visibleAdminTabs = (me: MeResponse | null) => {
  const permitted = ADMIN_TABS.filter(x => x.permission !== null && hasPermission(me, x.permission))
  return permitted.length === 0 ? [] : ADMIN_TABS.filter(x => x.permission === null || permitted.includes(x))
}

export const canOpenAdmin = (me: MeResponse | null) => visibleAdminTabs(me).length > 0

// "Hesabım" görünümü (#account): menüdeki kullanıcı adına basınca açılır; misafire kapalı.
export const ACCOUNT_HASH = '#account'

// Hesap silindiyse ilk kayıt tarihi de gösterilir (yeniden açılan hesapta iki tarih farklıdır; aynı gün sayılırsa gösterilmez).
export const showFirstSignUp = (me: MeResponse | null) =>
  !!me?.createdAt && !!me.firstCreatedAt && me.firstCreatedAt.slice(0, 10) !== me.createdAt.slice(0, 10)

// Hash'i adres çubuğundan "#" bırakmadan kaldırır (maç ekranına dönüş, çıkış). hashchange tetiklenmez.
export const clearHash = () => history.pushState(null, '', location.pathname + location.search)