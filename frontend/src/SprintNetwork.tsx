import { useState, useEffect, useCallback } from 'react';
import { createPortal } from 'react-dom';
import type { SingleTaskDto, SprintExperienceSchedule, SprintExperienceWeek, TaskProjectDto } from './types';
import { api } from './api';
import { WeekCount, fmt, fmtRange, mondayOf, sundayOf, todayIso } from './SprintExperiences';
import { CalendarIcon } from './NavIcons';

// The network schedule a sprint carries: a new person to meet every week. The people are the tasks
// of the Tasks tab's "Network" project (matched by name, any case); completing the task means you
// met them. Start Sprint is refused until every week has one. Server side: SprintNetwork.cs.
//
// A person belongs to a week, not to a day of it (the user's call, 2026-12-31, as for experiences):
// the week is the one the task's due date falls in, scheduling sets the due date to the week's last
// day, the day page shows the week's people on every one of its days, and someone who already has
// a week is not offered again until that week has passed without the meeting.

export const NETWORK_PROJECT = 'Network';

const findNetwork = (projects: TaskProjectDto[]) =>
  projects.find(p => p.name.toLowerCase() === NETWORK_PROJECT.toLowerCase()) ?? null;

const cleanError = (e: unknown) => (e as Error).message.replace(/^API \d+: /, '');

interface Week { from: string; to: string; }
const sameWeek = (a: Week, b: Week) => a.from === b.from && a.to === b.to;

/**
 * Puts a person in a week, or unschedules them (null). The due date becomes the week's last day —
 * the server counts a person in the week their due date falls in, and the task reads as overdue
 * only after it — and the start date is pulled back to the week's first day when it would otherwise
 * start later. The task keeps everything else. An unscheduled person stays on the Network list,
 * just without a date.
 */
const setMeeting = (roadmapId: string, t: SingleTaskDto, week: Week | null, fallbackProjectId: string | null = null) =>
  api.updateTask(roadmapId, t.id, {
    title: t.title, priority: t.priority, estimatedHours: t.estimatedHours, weekdays: t.weekdays,
    startDate: week && t.startDate > week.from ? week.from : t.startDate, dueDate: week ? week.to : null,
    projectId: t.project?.id ?? fallbackProjectId,
  });

/**
 * Someone who already has a week: not met yet, with a due date whose Monday–Sunday week is not over.
 * Once that week passes without the meeting they are free to be scheduled again.
 */
const isScheduled = (t: SingleTaskDto) => !t.isCompleted && !!t.dueDate && sundayOf(t.dueDate) >= todayIso();

/**
 * Your Network list, opened from the sprint modal for one week: choose who to meet that week. Only
 * people who still need a week are offered; this week's own are chips at the top (× unschedules).
 * Someone new can be added right here; the Network project is created on first use.
 */
function NetworkPicker({ roadmapId, week, onChanged, onClose }: {
  roadmapId: string; week: SprintExperienceWeek; onChanged: () => void; onClose: () => void;
}) {
  const [tasks, setTasks] = useState<SingleTaskDto[] | null>(null);
  const [project, setProject] = useState<TaskProjectDto | null>(null);
  const [query, setQuery] = useState('');
  const [showDone, setShowDone] = useState(false);
  const [newName, setNewName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const load = useCallback(async () => {
    try {
      const p = findNetwork(await api.getTaskProjects(roadmapId));
      setProject(p);
      setTasks(p ? await api.getTasks(roadmapId, { projectId: p.id }) : []);
    } catch (e) { setError((e as Error).message); setTasks([]); }
  }, [roadmapId]);
  useEffect(() => { load(); }, [load]);

  useEffect(() => {
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } };
    document.addEventListener('keydown', key, true);
    return () => document.removeEventListener('keydown', key, true);
  }, [onClose]);

  const thisWeekIs: Week = { from: week.from, to: week.to };
  const inWeek = (t: SingleTaskDto) => !!t.dueDate && t.dueDate >= week.from && t.dueDate <= week.to;

  const meet = async (t: SingleTaskDto, wk: Week | null) => {
    setBusy(true); setError('');
    try { await setMeeting(roadmapId, t, wk, project?.id ?? null); await load(); onChanged(); }
    catch (e) { setError(cleanError(e)); }
    finally { setBusy(false); }
  };

  const addPerson = async () => {
    const title = newName.trim();
    if (!title) return;
    setBusy(true); setError('');
    try {
      const p = project ?? await api.createTaskProject(roadmapId, { name: NETWORK_PROJECT });
      await api.createTask(roadmapId, { title, priority: 'Medium', estimatedHours: 1, weekdays: null,
        startDate: week.from, dueDate: week.to, projectId: p.id });
      setNewName(''); await load(); onChanged();
    } catch (e) { setError(cleanError(e)); }
    finally { setBusy(false); }
  };

  const all = tasks ?? [];
  const thisWeek = all.filter(inWeek);
  const elsewhere = all.filter(t => !inWeek(t) && isScheduled(t)).length;
  const doneCount = all.filter(t => t.isCompleted && !inWeek(t)).length;
  const q = query.trim().toLowerCase();
  // Offered: people who still need a week — never scheduled, or whose week passed without the meeting.
  const open = all.filter(t => !t.isCompleted && !inWeek(t) && !isScheduled(t));
  const list = [...open, ...(showDone ? all.filter(t => t.isCompleted && !inWeek(t)) : [])]
    .filter(t => !q || t.title.toLowerCase().includes(q))
    .sort((a, b) => Number(a.isCompleted) - Number(b.isCompleted)
      || (a.dueDate ? 1 : 0) - (b.dueDate ? 1 : 0)
      || (a.dueDate ?? '').localeCompare(b.dueDate ?? '') || a.title.localeCompare(b.title));

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal nw-modal" onClick={e => e.stopPropagation()} role="dialog" aria-labelledby="nw-title">
        <div className="sp-top">
          <h2 id="nw-title">Network — who will you meet?</h2>
          <button className="btn btn-sm btn-ghost" onClick={onClose} aria-label="Close">✕</button>
        </div>

        <div className="xp-sched-bar">
          <div style={{ minWidth: 0 }}>
            <div>Week of <strong>{fmtRange(week.from, week.to)}</strong></div>
            <div style={{ color: 'var(--text-secondary)', fontSize: 13 }}>
              No day to pick — a person shows on every day of the week.
              {elsewhere > 0 && ` ${elsewhere} already in another week ${elsewhere === 1 ? 'is' : 'are'} not listed.`}
            </div>
            <div role="group" aria-label="Meeting this week" style={{ display: 'flex', gap: 6, flexWrap: 'wrap', alignItems: 'center', marginTop: 8, fontSize: 13 }}>
              <span style={{ color: 'var(--text-secondary)' }}>{thisWeek.length === 0 ? 'Nobody this week yet' : `${thisWeek.length} this week:`}</span>
              {thisWeek.map(t => (
                <span key={t.id} className="xp-tag on xp-week-chip" style={t.isCompleted ? { paddingRight: 8 } : undefined}>
                  {t.isCompleted ? '✓ ' : ''}{t.title}
                  {!t.isCompleted && (
                    <button type="button" className="xp-week-x" disabled={busy} onClick={() => meet(t, null)}
                      title={`Unschedule ${t.title} — they stay on your list`} aria-label={`Unschedule ${t.title}`}>×</button>
                  )}
                </span>
              ))}
            </div>
          </div>
        </div>

        {error && <div className="sp-error" role="alert">{error}</div>}

        <div className="nw-tools">
          <input type="text" value={query} onChange={e => setQuery(e.target.value)} placeholder="Search people…" aria-label="Search people" />
          {doneCount > 0 && (
            <label className="nw-toggle"><input type="checkbox" checked={showDone} onChange={e => setShowDone(e.target.checked)} /> Show met ({doneCount})</label>
          )}
        </div>

        <div className="nw-list" role="list">
          {tasks === null ? <p className="sp-muted">Loading…</p>
            : list.length === 0
              ? <p className="sp-muted">{all.length === 0
                  ? `Your ${NETWORK_PROJECT} list is empty — add the first person below.`
                  : q ? 'Nobody matches.'
                  : 'Everyone on your list already has a week — add someone new below.'}</p>
              : list.map(t => (
                <div key={t.id} className={`nw-person ${t.isCompleted ? 'met' : ''}`} role="listitem">
                  <span className="nw-avatar" aria-hidden="true">{t.title.trim().slice(0, 1).toUpperCase()}</span>
                  <span className="nw-name">
                    <span>{t.title}</span>
                    <span className="nw-meta">
                      {t.isCompleted ? `Met ${t.completedDate ? fmt(t.completedDate) : ''}`
                        : t.dueDate ? `Was planned for ${fmtRange(mondayOf(t.dueDate), sundayOf(t.dueDate))} — not met` : 'Not scheduled'}
                    </span>
                  </span>
                  {t.isCompleted ? <span className="nw-badge">✓ Met</span>
                    : (
                      <button className="btn btn-sm btn-accent" disabled={busy} onClick={() => meet(t, thisWeekIs)}>
                        <CalendarIcon ink="var(--accent)" tone="#fff" /> {t.dueDate ? 'Move to this week' : 'Meet this week'}
                      </button>
                    )}
                </div>
              ))}
        </div>

        <div className="nw-add">
          <input type="text" value={newName} onChange={e => setNewName(e.target.value)} placeholder="Someone new…"
            aria-label="Add a person" onKeyDown={e => { if (e.key === 'Enter') addPerson(); }} />
          <button className="btn btn-sm" disabled={busy || !newName.trim()} onClick={addPerson}>Add · meet this week</button>
        </div>
        <div className="sp-hint">People are the tasks of the Tasks tab's “{NETWORK_PROJECT}” project; the due date marks the week (its last day), completing the task means you met.</div>
      </div>
    </div>
  );
}

/**
 * Moving one person to another week, opened from their row in the sprint's week list: any week of
 * the sprint in one tap, any other week by picking a day in it, or unschedule. Says what the move
 * does to the weeks — a week left with nobody blocks Start Sprint.
 */
function RescheduleDialog({ roadmapId, person, weeks, onChanged, onClose }: {
  roadmapId: string; person: { id: string; title: string; date: string };
  weeks: SprintExperienceWeek[]; onChanged: () => void; onClose: () => void;
}) {
  const [task, setTask] = useState<SingleTaskDto | null>(null);
  const [target, setTarget] = useState<Week | null>(null);
  const [otherDay, setOtherDay] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    (async () => {
      try {
        const p = findNetwork(await api.getTaskProjects(roadmapId));
        const t = p ? (await api.getTasks(roadmapId, { projectId: p.id })).find(x => x.id === person.id) : undefined;
        if (t) setTask(t); else setError(`${person.title} is no longer on your ${NETWORK_PROJECT} list.`);
      } catch (e) { setError(cleanError(e)); }
    })();
  }, [roadmapId, person.id, person.title]);

  useEffect(() => {
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } };
    document.addEventListener('keydown', key, true);
    return () => document.removeEventListener('keydown', key, true);
  }, [onClose]);

  // A day's week: the sprint's own (clipped) week when it is in the sprint, else the calendar week.
  const sprintWeekOf = (d: string) => weeks.find(w => d >= w.from && d <= w.to) ?? null;
  const weekOf = (d: string): Week => { const w = sprintWeekOf(d); return w ? { from: w.from, to: w.to } : { from: mondayOf(d), to: sundayOf(d) }; };
  const fromWeek = sprintWeekOf(person.date);
  const current = weekOf(person.date);
  const today = todayIso();
  const moved = !!target && !sameWeek(target, current);
  const inSprint = !!target && weeks.some(w => sameWeek(w, target));
  // What the move does to the weeks: the week it leaves may drop below its one person.
  const leavesShort = moved && !!fromWeek && fromWeek.scheduled - 1 < fromWeek.required;

  const save = async (wk: Week | null) => {
    if (!task) return;
    setBusy(true); setError('');
    try { await setMeeting(roadmapId, task, wk); onChanged(); onClose(); }
    catch (e) { setError(cleanError(e)); setBusy(false); }
  };

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal nw-modal nw-resched" onClick={e => e.stopPropagation()} role="dialog" aria-labelledby="nw-rs-title">
        <div className="sp-top">
          <h2 id="nw-rs-title">Reschedule {person.title}</h2>
          <button className="btn btn-sm btn-ghost" onClick={onClose} aria-label="Close">✕</button>
        </div>
        <div className="sp-muted">Now in the week of <strong>{fmtRange(current.from, current.to)}</strong>.</div>

        {error && <div className="sp-error" role="alert">{error}</div>}

        <div className="hb-chips" role="group" aria-label="Weeks of this sprint">
          {weeks.map(w => (
            <button key={w.weekStart} type="button"
              className={`hb-chip nw-daychip ${target && sameWeek(w, target) ? 'on' : ''} ${sameWeek(w, current) ? 'was' : ''}`}
              aria-pressed={!!target && sameWeek(w, target)} disabled={sameWeek(w, current) || w.to < today}
              onClick={() => { setTarget({ from: w.from, to: w.to }); setOtherDay(''); }}>
              {fmtRange(w.from, w.to)} · {w.scheduled === 0 ? 'nobody yet' : `${w.scheduled} planned`}
            </button>
          ))}
        </div>

        <label className="nw-day">Another week — any day in it
          <input type="date" value={otherDay} min={today}
            onChange={e => { const d = e.target.value; setOtherDay(d); if (d) setTarget(weekOf(d)); }} />
        </label>

        <div className="nw-impact" aria-live="polite">
          {!moved ? 'Pick a new week.'
            : <>Moves to the week of <strong>{fmtRange(target!.from, target!.to)}</strong>{inSprint ? '' : ' — outside this sprint'}.</>}
          {leavesShort && (
            <div className="nw-warn">The week of {fmtRange(fromWeek!.from, fromWeek!.to)} will have nobody — pick someone else for it before starting the sprint.</div>
          )}
        </div>

        <div className="nw-actions">
          <button className="btn btn-sm btn-ghost" disabled={busy || !task} onClick={() => save(null)}
            title="Take the week off — they stay on your Network list">Unschedule</button>
          <span style={{ flex: 1 }} />
          <button className="btn btn-sm" onClick={onClose}>Cancel</button>
          <button className="btn btn-sm btn-accent" disabled={busy || !task || !moved} onClick={() => save(target)}>
            <CalendarIcon ink="var(--accent)" tone="#fff" /> {moved ? `Move to ${fmtRange(target!.from, target!.to)}` : 'Move'}
          </button>
        </div>
      </div>
    </div>
  );
}

/**
 * Sprint modal, draft sprint: who you meet, week by week. "+ Add" opens your Network list for the
 * week; "Reschedule" on a person moves them to another week (or unschedules them).
 */
export function SprintNetworkChecklist({ roadmapId, schedule, onChanged }: {
  roadmapId: string; schedule: SprintExperienceSchedule; onChanged: () => void;
}) {
  const [week, setWeek] = useState<SprintExperienceWeek | null>(null);
  const [moving, setMoving] = useState<{ id: string; title: string; date: string } | null>(null);
  return (
    <div style={{ width: '100%', padding: '8px 12px', background: 'var(--bg-secondary)', borderRadius: 'var(--radius-sm)', fontSize: 13 }}>
      {schedule.weeks.map((w, i) => (
        <div key={w.weekStart} style={{ padding: '6px 0', borderTop: i === 0 ? 'none' : '1px solid var(--border-subtle)' }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
            <span style={{ fontWeight: 600, whiteSpace: 'nowrap' }}>{fmtRange(w.from, w.to)}</span>
            <WeekCount w={w} mode="schedule" />
            <span style={{ flex: 1 }} />
            <button className="btn btn-sm" style={{ flexShrink: 0 }} onClick={() => setWeek(w)}>+ Add</button>
          </div>
          {w.experiences.length > 0 && (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 2, marginTop: 4 }}>
              {w.experiences.map(p => (
                <div key={p.id} className="nw-row">
                  <span style={{ width: 14, color: p.status === 'done' ? 'var(--success)' : 'var(--text-muted)' }}>{p.status === 'done' ? '✓' : '○'}</span>
                  <span style={{ flex: 1, minWidth: 0 }}>{p.title}</span>
                  {p.status !== 'done' && (
                    <button className="btn btn-sm btn-ghost nw-move" onClick={() => setMoving({ id: p.id, title: p.title, date: p.date })}
                      aria-label={`Reschedule ${p.title}`} title={`Reschedule ${p.title}`}>
                      <CalendarIcon /> <span>Reschedule</span>
                    </button>
                  )}
                </div>
              ))}
            </div>
          )}
        </div>
      ))}
      {week && createPortal(
        <NetworkPicker roadmapId={roadmapId} week={week} onChanged={onChanged} onClose={() => setWeek(null)} />,
        document.body)}
      {moving && createPortal(
        <RescheduleDialog roadmapId={roadmapId} person={moving} weeks={schedule.weeks} onChanged={onChanged} onClose={() => setMoving(null)} />,
        document.body)}
    </div>
  );
}
