import type { ReactNode } from 'react';
import { Tile } from './NavIcons';

/**
 * Icons for the sprint schedules (Performance and the Week tab): a tile per experience category, one
 * for each section, and the done / planned / missed mark. Same app-icon tiles as NavIcons, coloured
 * from the project palette, which has a value per theme. The category's name stays beside the tile,
 * so neither shape nor colour carries it alone.
 */

type Glyph = { tone: string; draw: (k: string) => ReactNode };
const line = (k: string, w = 1.6) => ({ stroke: k, strokeWidth: w, fill: 'none', strokeLinecap: 'round', strokeLinejoin: 'round' } as const);

const CATEGORY: Record<string, Glyph> = {
  // A steaming cup.
  breakfast: { tone: 'var(--pj-yellow)', draw: k => <>
    <path d="M6 10.5h9.6v3.7a4 4 0 0 1-4 4H10a4 4 0 0 1-4-4z" fill={k} />
    <path d="M15.6 11.6h1a1.9 1.9 0 0 1 0 3.8h-1.2" {...line(k, 1.5)} />
    <path d="M9 8.2c-.8-1 .8-1.6 0-2.7M12.6 8.2c-.8-1 .8-1.6 0-2.7" {...line(k, 1.3)} />
  </> },
  // A salad bowl.
  lunch: { tone: 'var(--pj-orange)', draw: k => <>
    <path d="M4.8 12h14.4a7.2 6.4 0 0 1-4.6 6h-5.2a7.2 6.4 0 0 1-4.6-6z" fill={k} />
    <circle cx="9" cy="9.3" r="1.9" fill={k} opacity=".75" />
    <circle cx="13" cy="8.2" r="2.2" fill={k} opacity=".9" />
    <circle cx="16.4" cy="10" r="1.4" fill={k} opacity=".7" />
  </> },
  // A cloche.
  dinner: { tone: 'var(--pj-violet)', draw: k => <>
    <path d="M5.4 15a6.6 6.6 0 0 1 13.2 0z" fill={k} />
    <circle cx="12" cy="7" r="1.3" fill={k} />
    <path d="M4.6 17.4h14.8" {...line(k, 1.7)} />
  </> },
  // An ice cream cone.
  dessert: { tone: 'var(--pj-magenta)', draw: k => <>
    <path d="M7.4 11.2a4.6 4.6 0 1 1 9.2 0z" fill={k} />
    <path d="M8.2 12.8h7.6L12 19.6z" fill={k} opacity=".75" />
  </> },
  // A heart.
  date: { tone: 'var(--pj-red)', draw: k =>
    <path d="M12 18.4c-3.6-2.5-6.6-5-6.6-8.2a3.5 3.5 0 0 1 6.6-1.7 3.5 3.5 0 0 1 6.6 1.7c0 3.2-3 5.7-6.6 8.2z" fill={k} /> },
  // A plane, climbing.
  travel: { tone: 'var(--pj-blue)', draw: k =>
    <path transform="rotate(45 12 12)" d="M12 4c.8 0 1.3.9 1.3 2v3.5l5.7 3.6v1.7l-5.7-1.7v3.4l1.8 1.4v1.3L12 18.4l-3.1.8v-1.3l1.8-1.4v-3.4L5 14.8v-1.7l5.7-3.6V6c0-1.1.5-2 1.3-2z" fill={k} /> },
  // A laptop.
  coworking: { tone: 'var(--pj-aqua)', draw: k => <>
    <rect x="6.2" y="7" width="11.6" height="8" rx="1.4" fill={k} fillOpacity=".25" stroke={k} strokeWidth="1.5" />
    <path d="M4.4 17.3h15.2" {...line(k, 1.8)} />
  </> },
  // Sparkles.
  misc: { tone: 'var(--pj-green)', draw: k => <>
    <path d="M10.6 6.4c.7 3.4 1.7 4.4 5 5.1-3.3.7-4.3 1.7-5 5.1-.7-3.4-1.7-4.4-5-5.1 3.3-.7 4.3-1.7 5-5.1z" fill={k} />
    <path d="M16.7 14.2c.3 1.6.8 2.1 2.4 2.4-1.6.3-2.1.8-2.4 2.4-.3-1.6-.8-2.1-2.4-2.4 1.6-.3 2.1-.8 2.4-2.4z" fill={k} opacity=".85" />
  </> },
};

/** The category's tile; an unknown or missing category gets Misc's sparkles. */
export function CategoryIcon({ category, size = 26 }: { category: string | null; size?: string | number }) {
  const g = CATEGORY[(category ?? '').toLowerCase()] ?? CATEGORY.misc;
  return <Tile size={size} ink="#fff" tone={g.tone}>{g.draw}</Tile>;
}

/** A peak with the sun over it — the Experiences section, as in the navigation. */
export function ExperiencesIcon({ size = '1.5em' }: { size?: string | number }) {
  return (
    <Tile size={size} ink="#fff" tone="var(--ic-experiences)">{k => <>
      <circle cx="16.6" cy="7.8" r="2" fill={k} opacity=".8" />
      <path d="M4 18 9.6 8.6l3.6 5.6 1.9-2.4L20 18z" fill={k} />
    </>}</Tile>
  );
}

/** Two people — the Network section. */
export function NetworkIcon({ size = '1.5em' }: { size?: string | number }) {
  return (
    <Tile size={size} ink="#fff" tone="var(--pj-aqua)">{k => <>
      <circle cx="15.6" cy="9.4" r="2.1" fill={k} opacity=".7" />
      <path d="M13.6 17.4h5.8c0-3-1.3-4.7-3.6-4.7-.8 0-1.5.2-2.1.6z" fill={k} opacity=".7" />
      <circle cx="9.4" cy="8.8" r="2.6" fill={k} />
      <path d="M4.4 17.8c0-3.4 1.9-5.3 5-5.3s5 1.9 5 5.3z" fill={k} />
    </>}</Tile>
  );
}

/** One person — a row of the Network section. */
export function PersonIcon({ size = 26 }: { size?: string | number }) {
  return (
    <Tile size={size} ink="#fff" tone="var(--pj-aqua)">{k => <>
      <circle cx="12" cy="8.8" r="3" fill={k} />
      <path d="M6 18.4c0-3.8 2.3-5.8 6-5.8s6 2 6 5.8z" fill={k} />
    </>}</Tile>
  );
}

/** Done (a filled check), missed (a filled cross) or still ahead (a dashed ring). */
export function StatusMark({ state, title }: { state: 'done' | 'missed' | 'planned'; title: string }) {
  const color = state === 'done' ? 'var(--success)' : state === 'missed' ? 'var(--danger)' : 'var(--text-muted)';
  return (
    <span title={title} style={{ display: 'inline-flex', flexShrink: 0, color }}>
      <svg viewBox="0 0 24 24" width="18" height="18" role="img" aria-label={title}>
        {state === 'planned'
          ? <circle cx="12" cy="12" r="8.6" {...line('currentColor', 2)} strokeDasharray="3.2 3.55" />
          : <>
            <circle cx="12" cy="12" r="10" fill="currentColor" />
            <path d={state === 'done' ? 'm7.6 12.4 3 3 5.8-6.2' : 'm8.6 8.6 6.8 6.8M15.4 8.6l-6.8 6.8'} {...line('var(--bg-secondary)', 2.3)} />
          </>}
      </svg>
    </span>
  );
}
