import { useState, useEffect, useCallback } from 'react';
import { createPortal } from 'react-dom';
import type { SingleTaskDto, SprintExperienceSchedule, SprintExperienceWeek, TaskProjectDto } from './types';
import { api } from './api';
import { WeekCount, fmt, fmtDay, fmtRange, todayIso } from './SprintExperiences';
import { CalendarIcon } from './NavIcons';

// The network schedule a sprint carries: a new person to meet every week. The people are the tasks
// of the Tasks tab's "Network" project (matched by name, any case); a task's due date is the
// meeting, and completing the task means you met them. Start Sprint is refused until every week has
// one. Server side: SprintNetwork.cs.

export const NETWORK_PROJECT = 'Network';

const findNetwork = (projects: TaskProjectDto[]) =>
  projects.find(p => p.name.toLowerCase() === NETWORK_PROJECT.toLowerCase()) ?? null;

const cleanError = (e: unknown) => (e as Error).message.replace(/^API \d+: /, '');

/**
 * Moves a person's meeting to `due`, or unschedules it (null). The task keeps everything else; its
 * start date is pulled back to the meeting when it would otherwise start after it, so it still shows
 * on the day. An unscheduled person stays on the Network list, just without a date.
 */
const setMeeting = (roadmapId: string, t: SingleTaskDto, due: string | null, fallbackProjectId: string | null = null) =>
  api.updateTask(roadmapId, t.id, {
    title: t.title, priority: t.priority, estimatedHours: t.estimatedHours, weekdays: t.weekdays,
    startDate: due && t.startDate > due ? due : t.startDate, dueDate: due,
    projectId: t.project?.id ?? fallbackProjectId,
  });

/** Every day from `from` to `to`, inclusive. */
const daysOf = (from: string, to: string) => {
  const out: string[] = [];
  for (let d = new Date(from + 'T00:00:00'); ; d.setDate(d.getDate() + 1)) {
    const iso = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    if (iso > to) break;
    out.push(iso);
  }
  return out;
};

/**
 * Your Network list, opened from the sprint modal for one week: pick a day, then choose who to meet
 * — that person's task gets the day as its due date (and starts no later than it, so it shows on the
 * day). Someone new can be added to the list right here; the Network project is created on first use.
 */
function NetworkPicker({ roadmapId, week, onChanged, onClose }: {
  roadmapId: string; week: SprintExperienceWeek; onChanged: () => void; onClose: () => void;
}) {
  const [tasks, setTasks] = useState<SingleTaskDto[] | null>(null);
  const [project, setProject] = useState<TaskProjectDto | null>(null);
  const [day, setDay] = useState(() => { const t = todayIso(); return t >= week.from && t <= week.to ? t : week.from; });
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

  const inWeek = (t: SingleTaskDto) => !!t.dueDate && t.dueDate >= week.from && t.dueDate <= week.to;

  const meet = async (t: SingleTaskDto, due: string | null = day) => {
    setBusy(true); setError('');
    try { await setMeeting(roadmapId, t, due, project?.id ?? null); await load(); onChanged(); }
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
        startDate: day, dueDate: day, projectId: p.id });
      setNewName(''); await load(); onChanged();
    } catch (e) { setError(cleanError(e)); }
    finally { setBusy(false); }
  };

  const q = query.trim().toLowerCase();
  const list = (tasks ?? [])
    .filter(t => showDone || !t.isCompleted)
    .filter(t => !q || t.title.toLowerCase().includes(q))
    .sort((a, b) => Number(a.isCompleted) - Number(b.isCompleted)
      || Number(inWeek(a)) - Number(inWeek(b))
      || (a.dueDate ? 1 : 0) - (b.dueDate ? 1 : 0)
      || (a.dueDate ?? '').localeCompare(b.dueDate ?? '') || a.title.localeCompare(b.title));
  const thisWeek = (tasks ?? []).filter(inWeek);
  const doneCount = (tasks ?? []).filter(t => t.isCompleted).length;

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
              {thisWeek.length === 0 ? 'Nobody scheduled yet' : `Meeting ${thisWeek.map(t => t.title).join(', ')}`}
            </div>
          </div>
          <span style={{ flex: 1 }} />
          <label className="nw-day">Day
            <input type="date" value={day} min={week.from} max={week.to} onChange={e => e.target.value && setDay(e.target.value)} />
          </label>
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
              ? <p className="sp-muted">{(tasks ?? []).length === 0
                  ? `Your ${NETWORK_PROJECT} list is empty — add the first person below.`
                  : 'Nobody matches.'}</p>
              : list.map(t => {
                const here = inWeek(t);
                return (
                  <div key={t.id} className={`nw-person ${here ? 'here' : ''} ${t.isCompleted ? 'met' : ''}`} role="listitem">
                    <span className="nw-avatar" aria-hidden="true">{t.title.trim().slice(0, 1).toUpperCase()}</span>
                    <span className="nw-name">
                      <span>{t.title}</span>
                      <span className="nw-meta">
                        {t.isCompleted ? `Met ${t.completedDate ? fmt(t.completedDate) : ''}`
                          : here ? `This week · ${fmtDay(t.dueDate!)}`
                          : t.dueDate ? `Planned ${fmt(t.dueDate)}` : 'Not scheduled'}
                      </span>
                    </span>
                    {t.isCompleted ? <span className="nw-badge">✓ Met</span>
                      : here && t.dueDate === day ? <span className="nw-badge on">✓ {fmtDay(day)}</span>
                      : (
                        <button className="btn btn-sm btn-accent" disabled={busy} onClick={() => meet(t)}>
                          <CalendarIcon ink="var(--accent)" tone="#fff" /> {t.dueDate ? `Move to ${fmtDay(day)}` : `Meet ${fmtDay(day)}`}
                        </button>
                      )}
                    {!t.isCompleted && t.dueDate && (
                      <button className="btn btn-sm btn-ghost nw-unschedule" disabled={busy} onClick={() => meet(t, null)}
                        title={`Unschedule ${t.title} — they stay on your list`} aria-label={`Unschedule ${t.title}`}>✕</button>
                    )}
                  </div>
                );
              })}
        </div>

        <div className="nw-add">
          <input type="text" value={newName} onChange={e => setNewName(e.target.value)} placeholder="Someone new…"
            aria-label="Add a person" onKeyDown={e => { if (e.key === 'Enter') addPerson(); }} />
          <button className="btn btn-sm" disabled={busy || !newName.trim()} onClick={addPerson}>Add · meet {fmtDay(day)}</button>
        </div>
        <div className="sp-hint">People are the tasks of the Tasks tab's “{NETWORK_PROJECT}” project; the due date is the meeting, completing the task means you met.</div>
      </div>
    </div>
  );
}

/**
 * Moving one person's meeting, opened from their row in the sprint's week list: any day of the
 * sprint in one tap (grouped by week), any other date from the date field, or unschedule. Says what
 * the move does to the weeks — a week left with nobody blocks Start Sprint.
 */
function RescheduleDialog({ roadmapId, person, weeks, onChanged, onClose }: {
  roadmapId: string; person: { id: string; title: string; date: string };
  weeks: SprintExperienceWeek[]; onChanged: () => void; onClose: () => void;
}) {
  const [task, setTask] = useState<SingleTaskDto | null>(null);
  const [day, setDay] = useState(person.date);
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

  const weekOf = (d: string) => weeks.find(w => d >= w.from && d <= w.to) ?? null;
  const fromWeek = weekOf(person.date);
  const toWeek = weekOf(day);
  const today = todayIso();
  // What the move does to the weeks: the week it leaves may drop below its one person.
  const leavesShort = fromWeek && fromWeek !== toWeek && fromWeek.scheduled - 1 < fromWeek.required;

  const save = async (due: string | null) => {
    if (!task) return;
    setBusy(true); setError('');
    try { await setMeeting(roadmapId, task, due); onChanged(); onClose(); }
    catch (e) { setError(cleanError(e)); setBusy(false); }
  };

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal nw-modal nw-resched" onClick={e => e.stopPropagation()} role="dialog" aria-labelledby="nw-rs-title">
        <div className="sp-top">
          <h2 id="nw-rs-title">Reschedule {person.title}</h2>
          <button className="btn btn-sm btn-ghost" onClick={onClose} aria-label="Close">✕</button>
        </div>
        <div className="sp-muted">Now meeting on <strong>{fmtDay(person.date)}</strong> ({fmt(person.date)}).</div>

        {error && <div className="sp-error" role="alert">{error}</div>}

        <div className="nw-weeks">
          {weeks.map(w => (
            <div key={w.weekStart} className="nw-week">
              <div className="nw-week-head">{fmtRange(w.from, w.to)}<span>{w.scheduled === 0 ? 'nobody yet' : `${w.scheduled} planned`}</span></div>
              <div className="hb-chips">
                {daysOf(w.from, w.to).map(d => (
                  <button key={d} type="button" className={`hb-chip nw-daychip ${d === day ? 'on' : ''} ${d === person.date ? 'was' : ''}`}
                    aria-pressed={d === day} onClick={() => setDay(d)} disabled={d < today && d !== person.date}>
                    {fmtDay(d)}
                  </button>
                ))}
              </div>
            </div>
          ))}
        </div>

        <label className="nw-day">Or another date
          <input type="date" value={day} onChange={e => e.target.value && setDay(e.target.value)} />
        </label>

        <div className="nw-impact" aria-live="polite">
          {day === person.date ? 'Pick a new day.'
            : <>Moves to <strong>{fmtDay(day)}</strong>, {fmt(day)}{toWeek ? <> — week of {fmtRange(toWeek.from, toWeek.to)}</> : ' — outside this sprint'}.</>}
          {day !== person.date && leavesShort && (
            <div className="nw-warn">The week of {fmtRange(fromWeek!.from, fromWeek!.to)} will have nobody — pick someone else for it before starting the sprint.</div>
          )}
        </div>

        <div className="nw-actions">
          <button className="btn btn-sm btn-ghost" disabled={busy || !task} onClick={() => save(null)}
            title="Take the date off — they stay on your Network list">Unschedule</button>
          <span style={{ flex: 1 }} />
          <button className="btn btn-sm" onClick={onClose}>Cancel</button>
          <button className="btn btn-sm btn-accent" disabled={busy || !task || day === person.date} onClick={() => save(day)}>
            <CalendarIcon ink="var(--accent)" tone="#fff" /> Move to {fmtDay(day)}
          </button>
        </div>
      </div>
    </div>
  );
}

/**
 * Sprint modal, draft sprint: who you meet, week by week. "+ Add" opens your Network list for the
 * week; "Reschedule" on a person moves their meeting (or unschedules it).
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
                  <span style={{ fontSize: 12, color: 'var(--text-muted)', whiteSpace: 'nowrap' }}>{fmtDay(p.date)}</span>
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
