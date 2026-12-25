export type ColorMode = 'system' | 'dark' | 'light'

export function readColorMode(value: string | null): ColorMode {
  return value === 'dark' || value === 'light' ? value : 'system'
}

export function resolveTheme(mode: ColorMode, systemDark: boolean) {
  return mode === 'system' ? (systemDark ? 'dark' : 'light') : mode
}

export const palettes = ['star', 'sakura', 'classic', 'chick'] as const
export type Palette = typeof palettes[number]
export type Appearance = { palette: Palette; icon: Palette | null }

// The old apap.palette did not include icons. Start every installation on Star
// once, keeping the existing light/dark preference in its own key.
export const appearanceKey = 'apap.appearance.v2'
const valid = (id: unknown): id is Palette => palettes.some(key => key === id)

export function readAppearance(value: string | null): Appearance {
  try {
    const saved = value && JSON.parse(value)
    if (valid(saved?.palette)) return { palette: saved.palette, icon: valid(saved.icon) ? saved.icon : null }
  } catch { /* A damaged local preference should never block startup. */ }
  return { palette: 'star', icon: null }
}

export function currentIcon({ palette, icon }: Appearance) {
  return icon ?? palette
}

export function iconUrl(key: Palette) {
  if (key === 'classic') return './mark.svg'
  if (key === 'chick') return new URL('./chick-mark.svg', import.meta.url).href
  return './brand/' + key + '.webp'
}
