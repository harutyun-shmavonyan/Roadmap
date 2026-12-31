import { useState, useEffect, useCallback, useMemo } from 'react';
import { createPortal } from 'react-dom';
import { ExperienceForm, ExperiencesPage, buildTagsByCategory } from './ExperiencesPage';
import type { ExperienceDto, SprintExperienceRef, SprintExperienceSchedule, SprintExperienceWeek } from './types';
import { api } from './api';
import { CategoryIcon, ExperiencesIcon, NetworkIcon, PersonIcon, StatusMark } from './ExperienceIcons';

// The experiences schedule a sprint carries: at least 2 experiences in each Monday–Sunday week (a
// clipped week owes its share, rounded up). Start Sprint is refused until every week has them;
// Performance and the week view show how many were actually had. The rows themselves live in the
// Experiences tab — this only reads them, and the sprint modal can add a missing plan.
//
// An experience belongs to a week, not to a day of it (the user's call, 2026-12-31): the week is
// the one its start date falls in, scheduling sets the whole week as its period, every day page of
// that week shows it, and it reads as missed only once the week is over.

/** What a done experience earns its sprint — SprintExperiences.PointsPerDone on the server. */
const POINTS_PER_DONE = 5;

export const todayIso = () => {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
};

export const fmt = (iso: string) =>
  new Date(iso + 'T00:00:00').toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
/** "Nov 24 – 30" within a month, "Nov 30 – Dec 6" across one, "Dec 7" for a single day. */
export const fmtRange = (from: string, to: string) => {
  if (from === to) return fmt(from);
  const [a, b] = [new Date(from + 'T00:00:00'), new Date(to + 'T00:00:00')];
  return a.getMonth() === b.getMonth() ? `${fmt(from)} – ${b.getDate()}` : `${fmt(from)} – ${fmt(to)}`;
};
/** "Mon 30" — weekday first, whatever order the locale would pick. */
export const fmtDay = (iso: string) => {
  const d = new Date(iso + 'T00:00:00');
  return `${d.toLocaleDateString(undefined, { weekday: 'short' })} ${d.getDate()}`;
};

/** When an experience is: its day, or its whole period ("Nov 24 – 30"). */
const fmtWhen = (e: SprintExperienceRef) => e.endDate && e.endDate > e.date ? fmtRange(e.date, e.endDate) : fmtDay(e.date);

/** yyyy-MM-dd shifted by whole days (local calendar). */
const addDays = (iso: string, n: number) => {
  const d = new Date(iso + 'T00:00:00');
  d.setDate(d.getDate() + n);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
};
/** The Monday of the Monday–Sunday week a day is in — SprintExperiences.MondayOf on the server. */
export const mondayOf = (iso: string) => addDays(iso, -((new Date(iso + 'T00:00:00').getDay() + 6) % 7));

/**
 * What a week's list says next to one of its rows. An experience belongs to the week, so one that
 * lies inside it says nothing; only a period running past the week (a trip) is spelled out.
 * A person to meet keeps the day — that one is a date.
 */
const whenInWeek = (e: SprintExperienceRef, w: SprintExperienceWeek, kind: ScheduleKind) =>
  kind === 'network' ? fmtWhen(e) : (e.endDate ?? e.date) > w.to ? fmtRange(e.date, e.endDate!) : '';

/** done of required, with how many are scheduled — the colour says whether the week's minimum is met. */
export function WeekCount({ w, mode, doneWord = 'done' }: { w: SprintExperienceWeek; mode: 'schedule' | 'done'; doneWord?: string }) {
  const ended = w.to < todayIso();
  const metDone = w.done >= w.required;
  const color = mode === 'schedule'
    ? (w.met ? 'var(--success)' : 'var(--danger)')
    : metDone ? 'var(--success)' : ended ? 'var(--danger)' : w.met ? 'var(--text-muted)' : 'var(--warning)';
  return (
    <span style={{ fontFamily: 'var(--font-mono)', fontSize: 12, fontWeight: 600, color }}>
      {mode === 'schedule'
        ? `${w.scheduled}/${w.required} scheduled`
        : `${w.done}/${w.required} ${doneWord} · ${w.scheduled} scheduled`}
    </span>
  );
}

/** The two sprint schedules share one shape; these are the words and extras that differ. */
export type ScheduleKind = 'experiences' | 'network';
const KIND = {
  experiences: { title: 'Experiences', doneWord: 'done', empty: 'No experiences scheduled this week.', points: true, doneTitle: 'Done', missedTitle: 'Week over — not marked done' },
  network: { title: 'Network', doneWord: 'met', empty: 'Nobody to meet this week.', points: false, doneTitle: 'Met', missedTitle: 'Date passed — task not completed' },
} as const;

const SectionIcon = ({ kind }: { kind: ScheduleKind }) => (
  <span style={{ marginRight: 8 }}>{kind === 'network' ? <NetworkIcon /> : <ExperiencesIcon />}</span>
);

function ExperienceList({ w, kind = 'experiences' }: { w: SprintExperienceWeek; kind?: ScheduleKind }) {
  const today = todayIso();
  const K = KIND[kind];
  if (w.experiences.length === 0)
    return <div style={{ fontSize: 13, color: 'var(--text-muted)', padding: '4px 0' }}>{K.empty}</div>;
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
      {w.experiences.map(e => {
        const done = e.status === 'done';
        // A person to meet is missed once the day passes; an experience has the whole week (and a
        // period running past the week has until it is over).
        const last = e.endDate ?? e.date;
        const missed = !done && (kind === 'network' || last > w.to ? last : w.to) < today;
        const whenLabel = whenInWeek(e, w, kind);
        return (
          <div key={e.id} style={{ display: 'flex', alignItems: 'center', gap: 10, padding: '8px 12px',
            background: 'var(--bg-secondary)', borderRadius: 'var(--radius-sm)', fontSize: 14 }}>
            {kind === 'network' ? <PersonIcon /> : <CategoryIcon category={e.category} />}
            <span style={{ flex: 1, minWidth: 0, color: missed ? 'var(--text-muted)' : undefined }}>{e.title}</span>
            {e.category && <span style={{ fontSize: 11, color: 'var(--text-muted)', border: '1px solid var(--border-subtle)', borderRadius: 4, padding: '1px 6px' }}>{e.category}</span>}
            {done && K.points && <span style={{ fontSize: 12, color: 'var(--accent)', fontFamily: 'var(--font-mono)', fontWeight: 600 }}>+{POINTS_PER_DONE}pt</span>}
            {whenLabel && <span style={{ fontSize: 12, color: 'var(--text-muted)', whiteSpace: 'nowrap' }}>{whenLabel}</span>}
            <StatusMark state={done ? 'done' : missed ? 'missed' : 'planned'} title={done ? K.doneTitle : missed ? K.missedTitle : 'Planned'} />
          </div>
        );
      })}
    </div>
  );
}

/** Performance: the whole sprint, a summary line and one block per week. */
export function SprintExperiencesSection({ schedule, kind = 'experiences' }: { schedule: SprintExperienceSchedule; kind?: ScheduleKind }) {
  const K = KIND[kind];
  return (
    <div className="perf-section">
      <h2><SectionIcon kind={kind} />{K.title}
        <span style={{ marginLeft: 8, fontSize: 12, fontWeight: 600, fontFamily: 'var(--font-mono)',
          color: schedule.done >= schedule.required ? 'var(--success)' : 'var(--text-muted)' }}>
          {schedule.done}/{schedule.required} {K.doneWord} · {schedule.scheduled} scheduled · min {schedule.perWeek}/week
        </span>
        {K.points && schedule.earnedPoints > 0 && (
          <span style={{ marginLeft: 8, fontSize: 12, fontWeight: 600, color: 'var(--success)', fontFamily: 'var(--font-mono)' }}>
            +{schedule.earnedPoints}pt earned
          </span>
        )}
      </h2>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
        {schedule.weeks.map(w => (
          <div key={w.weekStart}>
            <div style={{ display: 'flex', alignItems: 'baseline', gap: 10, marginBottom: 6 }}>
              <span style={{ fontSize: 13, fontWeight: 600 }}>{fmt(w.from)} – {fmt(w.to)}</span>
              <WeekCount w={w} mode="done" doneWord={K.doneWord} />
            </div>
            <ExperienceList w={w} kind={kind} />
          </div>
        ))}
      </div>
    </div>
  );
}

/** Week view: just this week. */
export function WeekExperiencesSection({ week, kind = 'experiences' }: { week: SprintExperienceWeek; kind?: ScheduleKind }) {
  const K = KIND[kind];
  return (
    <div className="perf-section">
      <h2><SectionIcon kind={kind} />{K.title} <span style={{ marginLeft: 8 }}><WeekCount w={week} mode="done" doneWord={K.doneWord} /></span>
        {K.points && week.earnedPoints > 0 && (
          <span style={{ marginLeft: 8, fontSize: 12, fontWeight: 600, color: 'var(--success)', fontFamily: 'var(--font-mono)' }}>
            +{week.earnedPoints}pt
          </span>
        )}
      </h2>
      <ExperienceList w={week} kind={kind} />
    </div>
  );
}

/**
 * Day page: every experience of this day's week — the same cards on each of its seven days, because
 * an experience is scheduled for a week, not for a day of it. A period that began in an earlier
 * week (a trip) is shown on the days it covers. The box marks one done (or back to planned), the
 * title opens the experience form. Shown with or without a sprint.
 */
export function DayExperiences({ all, date, onChanged }: { all: ExperienceDto[]; date: string; onChanged: () => Promise<void> | void }) {
  const [editing, setEditing] = useState<ExperienceDto | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState('');
  const tagsByCategory = useMemo(() => buildTagsByCategory(all), [all]);
  const monday = mondayOf(date);
  const sunday = addDays(monday, 6);
  const today = all
    .filter(x => x.startDate && (
      (x.startDate >= monday && x.startDate <= sunday)                 // this week's
      || (x.startDate < monday && (x.endDate ?? x.startDate) >= date)  // or still running from an earlier one
    ))
    .sort((a, b) => a.startDate!.localeCompare(b.startDate!) || a.createdAt.localeCompare(b.createdAt));

  const toggle = async (x: ExperienceDto) => {
    setBusy(x.id); setError('');
    try { await api.setExperienceStatus(x.id, x.status === 'done' ? 'planned' : 'done'); await onChanged(); }
    catch (e) { setError((e as Error).message); }
    finally { setBusy(null); }
  };

  if (today.length === 0) return null;
  return (
    <div className="sched-tasks-row" role="group" aria-label="Experiences">
      {today.map(x => {
        const done = x.status === 'done';
        return (
          <div key={x.id} className={`sched-task-card ${done ? 'completed' : ''}`}>
            <button className={`task-check ${done ? 'checked' : ''}`} disabled={busy === x.id}
              aria-pressed={done} aria-label={`${x.title}: done`} title={done ? 'Back to planned' : 'Mark done'}
              onClick={() => toggle(x)}>{done ? '✓' : ''}</button>
            <CategoryIcon category={x.category} size={22} />
            <button type="button" className="task-title" title="Open in the experience form" onClick={() => setEditing(x)}
              style={{ background: 'none', border: 'none', padding: 0, color: 'inherit', font: 'inherit', textAlign: 'left', cursor: 'pointer' }}>
              {x.title}
            </button>
            <span className="task-meta">
              {x.startDate! < monday || (x.endDate ?? x.startDate!) > sunday
                ? fmtRange(x.startDate!, x.endDate ?? x.startDate!) : 'This week'} · {POINTS_PER_DONE}pt
            </span>
          </div>
        );
      })}
      {error && <span role="alert" style={{ color: 'var(--danger)', fontSize: 13 }}>{error}</span>}
      {editing && createPortal(
        <ExperienceForm x={editing} tagsByCategory={tagsByCategory}
          onCancel={() => setEditing(null)}
          onSaved={() => { setEditing(null); onChanged(); }} />,
        document.body)}
    </div>
  );
}

/**
 * Sprint modal, draft sprint: what Start needs, week by week. Each week lists its experiences
 * (click one to edit it in the Experiences tab's own form). "+ Add" opens the whole Experiences tab
 * over the sprint modal in schedule mode for that week — the same cards, filters, detail view and
 * form, plus "Add to this week" (calendar icon) on every planned card. There is no day to pick.
 */
export function SprintExperiencesChecklist({ schedule, onAdded, hideHeader }: { schedule: SprintExperienceSchedule; onAdded: () => void; hideHeader?: boolean }) {
  const [all, setAll] = useState<ExperienceDto[] | null>(null);
  const [tabWeek, setTabWeek] = useState<SprintExperienceWeek | null>(null);
  const [editing, setEditing] = useState<ExperienceDto | null>(null);
  const [error, setError] = useState('');

  const loadAll = useCallback(async () => {
    try { setAll(await api.getExperiences()); }
    catch (e) { setError((e as Error).message); setAll([]); }
  }, []);
  useEffect(() => { loadAll(); }, [loadAll]);

  const tagsByCategory = useMemo(() => buildTagsByCategory(all ?? []), [all]);
  const changed = useCallback(() => { loadAll(); onAdded(); }, [loadAll, onAdded]);

  return (
    <div style={{ width: '100%', padding: '8px 12px', background: 'var(--bg-secondary)', borderRadius: 'var(--radius-sm)', fontSize: 13 }}>
      {!hideHeader && (
        <div style={{ marginBottom: 6, color: schedule.ready ? 'var(--success)' : 'var(--text-secondary, var(--text-muted))' }}>
          {schedule.ready
            ? '✓ Experiences scheduled — ready to start'
            : `Schedule at least ${schedule.perWeek} experiences a week to start this sprint`}
        </div>
      )}
      {schedule.weeks.map((w, i) => (
        <div key={w.weekStart} style={{ padding: '6px 0', borderTop: hideHeader && i === 0 ? 'none' : '1px solid var(--border-subtle)' }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
            <span style={{ fontWeight: 600, whiteSpace: 'nowrap' }}>{fmtRange(w.from, w.to)}</span>
            <WeekCount w={w} mode="schedule" />
            <span style={{ flex: 1 }} />
            <button className="btn btn-sm" style={{ flexShrink: 0 }} onClick={() => setTabWeek(w)}>+ Add</button>
          </div>
          {w.experiences.length > 0 && (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 2, marginTop: 4 }}>
              {w.experiences.map(e => (
                <button key={e.id} type="button" title="Open in the experience form"
                  onClick={() => { const x = (all ?? []).find(a => a.id === e.id); if (x) setEditing(x); }}
                  style={{ display: 'flex', gap: 8, alignItems: 'center', padding: '3px 4px', background: 'none', border: 'none',
                    color: 'inherit', font: 'inherit', textAlign: 'left', cursor: 'pointer', borderRadius: 4 }}>
                  <span style={{ width: 14, color: e.status === 'done' ? 'var(--success)' : 'var(--text-muted)' }}>{e.status === 'done' ? '✓' : '○'}</span>
                  <span style={{ flex: 1, minWidth: 0 }}>{e.title}</span>
                  {e.category && <span style={{ fontSize: 11, color: 'var(--text-muted)' }}>{e.category}</span>}
                  {whenInWeek(e, w, 'experiences') && <span style={{ fontSize: 12, color: 'var(--text-muted)', whiteSpace: 'nowrap' }}>{whenInWeek(e, w, 'experiences')}</span>}
                </button>
              ))}
            </div>
          )}
        </div>
      ))}
      {error && <div style={{ color: 'var(--danger)', marginTop: 6 }}>{error}</div>}

      {/* Portals so the sprint modal's scrolling box never clips them; React events still bubble
          to the sprint modal's card, which stops them, so a click inside never closes it. */}
      {tabWeek && createPortal(
        <div className="modal-overlay" onClick={() => setTabWeek(null)}>
          <div className="modal xp-tab-modal" onClick={e => e.stopPropagation()} role="dialog" aria-label="Experiences">
            <ExperiencesPage schedule={{ from: tabWeek.from, to: tabWeek.to, onChanged: changed, onClose: () => setTabWeek(null) }} />
          </div>
        </div>,
        document.body)}
      {editing && createPortal(
        <ExperienceForm x={editing} tagsByCategory={tagsByCategory}
          onCancel={() => setEditing(null)}
          onSaved={() => { setEditing(null); changed(); }} />,
        document.body)}
    </div>
  );
}
