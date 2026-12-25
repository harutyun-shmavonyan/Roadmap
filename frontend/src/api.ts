import type { ReadingEdition, ReadingDetail, ReadingFeedback, ReadingSettings } from './ReadingPage';
import type { RoadmapSummary, RoadmapTree, NodeDto, CreateNodeRequest, ActionableItem,
  ActionItemStatus, SprintDto, WorkLogDto, ScheduleResponse, PerformanceSummary, StatusChangeDto,
  WeekPlan, WeekPlanGoal, WorkLogHistory, HabitDto, SprintHabitDto, ScheduleHabitDto,
  SingleTaskDto, SaveTaskRequest, TaskProjectDto, SaveTaskProjectRequest, ScheduleTaskDto, CustomLogDto, ScheduleBlockDef, ScheduleBlockMode, SprintGoalDto,
  NodeSubPointDto, ScheduleSubPointDto, NoteDto,
  FlashcardDto, FlashcardPromptDto, FlashcardStatsDto, FlashcardMemoryDto, FlashcardSessionDto, FlashcardGrade, FlashcardReviewResultDto, FlashcardPromptState,
  ArticleSummaryDto, ArticleDto, ArticleImageDto, ArticleFormat,
  NewsletterSummaryDto, NewsletterCursorDto, NewsletterRatingDto, RateNewsletterStoryRequest,
  JobRunDto, JobRunSummaryDto,
  VocabEntryDto, VocabStatsDto,
  MealDto, MealSlot, SaveMealRequest, FoodLogDayDto, FoodLogEntryDto, SaveFoodLogEntryRequest, NutritionTargetDto,
  CourseSummaryDto, CourseDetailDto, LessonDetailDto, CourseEventDto, CourseResumeDto,
  CourseStatus, LessonStatus,
  ExperienceDto, ExperienceImageDto, ExperienceStatus, SaveExperienceRequest,
  SignalRunDto, SignalRunSummaryDto, SignalDto, SprintExperienceSchedule,
  PortfolioDto, PortfolioListItemDto, PortfolioTransactionDto, SavePortfolioTransactionRequest, SavePortfolioRequest,
  PortfolioPerformanceDto, InstrumentDetailDto, InstrumentDto, WatchlistItemDto, SaveWatchlistRequest, InstrumentSearchResult,
  PortfolioRefreshResult } from './types';

const B = '/api/roadmaps';

// Signed in = the browser holds the session cookie (HttpOnly: this code never sees it, and
// neither can a script that gets into a page). Every request is same-origin, so fetch sends it
// by itself; nothing is kept in localStorage. Until 2026-12 a 30-day bearer token lived there —
// forget any that is still around.
try { localStorage.removeItem('roadmap_token'); } catch { /* storage off: nothing to forget */ }

async function req<T>(url: string, o?: RequestInit): Promise<T> {
  const r = await fetch(url, { headers: { 'Content-Type': 'application/json' }, ...o });
  if (r.status === 401) {
    // The session ended (signed out elsewhere, expired, or revoked): back to the sign-in screen.
    window.location.reload();
    throw new Error('Unauthorized');
  }
  if (!r.ok) throw new Error(`API ${r.status}: ${await r.text()}`);
  if (r.status === 204) return undefined as T; return r.json();
}

/** A call whose refusal is something to show the person (a wrong code, a weak password), not a crash. */
async function ask<T>(url: string, body?: unknown, method = 'POST'): Promise<{ ok: true; data: T } | { ok: false; status: number; error: string }> {
  let r: Response;
  try {
    r = await fetch(url, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
  } catch { return { ok: false, status: 0, error: 'Could not reach Roadmap. Check your connection.' }; }
  const text = await r.text();
  let data: unknown = null;
  try { data = text ? JSON.parse(text) : null; } catch { /* not JSON */ }
  if (r.ok) return { ok: true, data: data as T };
  const error = (data as { error?: string } | null)?.error
    ?? (r.status === 429 ? 'Too many tries. Wait a minute and try again.' : `Something went wrong (${r.status}).`);
  return { ok: false, status: r.status, error };
}

export interface AuthState { authenticated: boolean; twoFactorPending: boolean; methods: { password: boolean; google: boolean } }

export const auth = {
  state: async (): Promise<AuthState> => {
    try {
      const r = await fetch('/api/auth/state');
      if (r.ok) return await r.json();
    } catch { /* offline: fall through to "signed out" */ }
    return { authenticated: false, twoFactorPending: false, methods: { password: true, google: false } };
  },
  login: (password: string) => ask<{ twoFactorRequired: boolean }>('/api/auth/login', { password }),
  secondFactor: (code: string) => ask<{ ok: boolean }>('/api/auth/2fa', { code }),
  logout: async () => { try { await fetch('/api/auth/logout', { method: 'POST' }); } catch { /* signed out locally either way */ } },
};

export interface PasswordStrength { score: number; label: string; crackTime: string; warning: string | null; suggestions: string[]; acceptable: boolean; problem: string | null }
export interface SecuritySession { id: string; current: boolean; method: string; twoFactor: boolean; userAgent: string | null; ip: string | null; createdAt: string; lastSeenAt: string }
export interface SecurityApp { id: string; name: string; access: string; hosts: string[]; connectedAt: string; lastUsedAt: string | null }
export interface SecurityKey { id: string; name: string; prefix: string; access: string; tools: string[]; paths: string[]; issuedByApp: boolean; createdAt: string; expiresAt: string | null; lastUsedAt: string | null }
export interface SecurityOverview {
  password: { set: boolean; setAt: string | null; fromEnvironment: boolean; /** Just confirmed with Google: a new password needs no current one. */ resetReady: boolean };
  google: { configured: boolean; linked: boolean; email: string | null };
  twoFactor: { enabled: boolean; enabledAt: string | null; recoveryCodesLeft: number };
  legacy: { on: boolean; tokenLastUsedAt: string | null; mcpSecretConfigured: boolean; mcpSecretLastUsedAt: string | null };
  sessions: SecuritySession[]; apps: SecurityApp[]; keys: SecurityKey[];
}
export interface AuditEvent { id: number; at: string; kind: string; actor: string; detail: string | null; ok: boolean; ip: string | null }

const S = '/api/security';
export const security = {
  overview: () => req<SecurityOverview>(S),
  strength: (password: string) => ask<PasswordStrength>(`${S}/password/strength`, { password }),
  setPassword: (body: { current?: string; code?: string; reset?: boolean; password: string }) => ask<{ ok: boolean }>(`${S}/password`, body),
  startTwoFactor: () => ask<{ secret: string; uri: string }>(`${S}/2fa/start`),
  confirmTwoFactor: (code: string) => ask<{ recoveryCodes: string[] }>(`${S}/2fa/confirm`, { code }),
  disableTwoFactor: (code: string) => ask<{ ok: boolean }>(`${S}/2fa/disable`, { code }),
  newRecoveryCodes: (code: string) => ask<{ recoveryCodes: string[] }>(`${S}/2fa/recovery-codes`, { code }),
  revokeSession: (id: string) => ask<void>(`${S}/sessions/${id}`, undefined, 'DELETE'),
  revokeOtherSessions: () => ask<{ revoked: number }>(`${S}/sessions/revoke-others`),
  revokeApp: (id: string) => ask<void>(`${S}/apps/${encodeURIComponent(id)}`, undefined, 'DELETE'),
  createKey: (body: { name: string; access: string; expiresDays?: number; tools?: string[]; paths?: string[] }) =>
    ask<{ key: string; details: SecurityKey }>(`${S}/keys`, body),
  revokeKey: (id: string) => ask<void>(`${S}/keys/${id}`, undefined, 'DELETE'),
  setLegacy: (on: boolean) => ask<{ on: boolean }>(`${S}/legacy`, { on }),
  audit: (limit = 200) => req<AuditEvent[]>(`${S}/audit?limit=${limit}`),
};

export const api = {
  listRoadmaps: () => req<RoadmapSummary[]>(B),
  getTree: (r: string) => req<RoadmapTree>(`${B}/${r}/tree`),
  createRoadmap: (name: string, desc?: string) => req<RoadmapSummary>(B, { method: 'POST', body: JSON.stringify({ name, description: desc }) }),

  createNode: (r: string, body: CreateNodeRequest) => req<NodeDto>(`${B}/${r}/nodes`, { method: 'POST', body: JSON.stringify(body) }),
  updateNode: (r: string, n: string, body: Record<string, unknown>) => req<void>(`${B}/${r}/nodes/${n}`, { method: 'PUT', body: JSON.stringify(body) }),
  updateNodeStatus: (r: string, n: string, status: ActionItemStatus) => req<void>(`${B}/${r}/nodes/${n}/status`, { method: 'PATCH', body: JSON.stringify({ status }) }),
  deleteNode: (r: string, n: string) => req<void>(`${B}/${r}/nodes/${n}`, { method: 'DELETE' }),
  reorderNode: (r: string, nid: string, direction: 'up' | 'down') =>
    req<void>(`${B}/${r}/nodes/${nid}/reorder`, { method: 'PATCH', body: JSON.stringify({ direction }) }),
  moveNode: (r: string, nid: string, newParentId: string | null, sortOrder: number) =>
    req<void>(`${B}/${r}/nodes/${nid}/move`, { method: 'PATCH', body: JSON.stringify({ newParentId, sortOrder }) }),
  addCategoryLink: (r: string, nid: string, categoryId: string) =>
    req<{linkId: string; categoryId: string; categoryTitle: string}>(`${B}/${r}/nodes/${nid}/categories`, { method: 'POST', body: JSON.stringify({ categoryId }) }),
  removeCategoryLink: (r: string, nid: string, linkId: string) =>
    req<void>(`${B}/${r}/nodes/${nid}/categories/${linkId}`, { method: 'DELETE' }),

  getActionables: (r: string, status?: ActionItemStatus) => req<ActionableItem[]>(`${B}/${r}/actionables${status ? `?status=${status}` : ''}`),
  getSchedule: (r: string, date: string) => req<ScheduleResponse>(`${B}/${r}/schedule/${date}`),

  getSprints: (r: string) => req<SprintDto[]>(`${B}/${r}/sprints`),
  createSprint: (r: string, name: string, s: string, e: string, scoringMode?: string) => req<SprintDto>(`${B}/${r}/sprints`, { method: 'POST', body: JSON.stringify({ name, startDate: s, endDate: e, scoringMode }) }),
  startSprint: (r: string, sid: string) => req<SprintDto>(`${B}/${r}/sprints/${sid}/start`, { method: 'POST' }),
  deleteSprint: (r: string, sid: string) => req<void>(`${B}/${r}/sprints/${sid}`, { method: 'DELETE' }),
  closeSprint: (r: string, sid: string) => req<SprintDto>(`${B}/${r}/sprints/${sid}/close`, { method: 'PATCH' }),
  updateSprint: (r: string, sid: string, name: string, s: string, e: string) => req<SprintDto>(`${B}/${r}/sprints/${sid}`, { method: 'PATCH', body: JSON.stringify({ name, startDate: s, endDate: e }) }),
  toggleRelaxDay: (r: string, sid: string, date: string) => req<SprintDto>(`${B}/${r}/sprints/${sid}/relax/${date}`, { method: 'PATCH' }),
  getSprintNetwork: (r: string, sid: string) => req<SprintExperienceSchedule>(`${B}/${r}/sprints/${sid}/network`),
  getSprintExperiences: (r: string, sid: string) => req<SprintExperienceSchedule>(`${B}/${r}/sprints/${sid}/experiences`),
  getPerformance: (r: string, sid: string) => req<PerformanceSummary>(`${B}/${r}/sprints/${sid}/performance`),

  getWorkLogs: (r: string, date: string) => req<WorkLogDto[]>(`${B}/${r}/worklogs/${date}`),
  logWork: (r: string, nodeId: string, date: string, amount: number, note?: string) =>
    req<void>(`${B}/${r}/worklogs`, { method: 'POST', body: JSON.stringify({ nodeId, date, amount, note }) }),
  updateWorkLog: (r: string, logId: string, amount: number, note?: string | null) =>
    req<void>(`${B}/${r}/worklogs/${logId}`, { method: 'PUT', body: JSON.stringify({ amount, note }) }),
  deleteWorkLog: (r: string, lid: string) => req<void>(`${B}/${r}/worklogs/${lid}`, { method: 'DELETE' }),

  getNodeHistory: (r: string, nid: string) => req<StatusChangeDto[]>(`${B}/${r}/nodes/${nid}/history`),
  getNodeLogs: (r: string, nid: string) => req<WorkLogHistory>(`${B}/${r}/nodes/${nid}/logs`),
  getRoadmapHistory: (r: string, limit?: number) => req<StatusChangeDto[]>(`${B}/${r}/history${limit ? `?limit=${limit}` : ''}`),

  getWeekPlan: (r: string, date: string) => req<WeekPlan | { noSprint: true }>(`${B}/${r}/weekplan/${date}`),
  addWeekGoal: (r: string, date: string, title: string, targetDesc?: string, targetAmt?: number, sprintGoalId?: string) =>
    req<WeekPlanGoal>(`${B}/${r}/weekplan/${date}/goals`, { method: 'POST', body: JSON.stringify({ title, targetDescription: targetDesc, targetAmount: targetAmt, sprintGoalId }) }),
  updateWeekGoal: (r: string, date: string, gid: string, body: Record<string, unknown>) =>
    req<void>(`${B}/${r}/weekplan/${date}/goals/${gid}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteWeekGoal: (r: string, date: string, gid: string) =>
    req<void>(`${B}/${r}/weekplan/${date}/goals/${gid}`, { method: 'DELETE' }),
  toggleWeekClose: (r: string, date: string, notes?: string) =>
    req<void>(`${B}/${r}/weekplan/${date}/close`, { method: 'PATCH', body: JSON.stringify({ notes }) }),

  // Habits
  getHabits: (r: string) => req<HabitDto[]>(`${B}/${r}/habits`),
  createHabit: (r: string, name: string) => req<HabitDto>(`${B}/${r}/habits`, { method: 'POST', body: JSON.stringify({ name }) }),
  deleteHabit: (r: string, hid: string) => req<void>(`${B}/${r}/habits/${hid}`, { method: 'DELETE' }),
  getSprintHabits: (r: string, sid: string) => req<SprintHabitDto[]>(`${B}/${r}/sprints/${sid}/habits`),
  addSprintHabit: (r: string, sid: string, habitId: string) => req<string>(`${B}/${r}/sprints/${sid}/habits`, { method: 'POST', body: JSON.stringify({ habitId }) }),
  removeSprintHabit: (r: string, sid: string, shid: string) => req<void>(`${B}/${r}/sprints/${sid}/habits/${shid}`, { method: 'DELETE' }),
  pauseSprintHabit: (r: string, sid: string, shid: string) => req<void>(`${B}/${r}/sprints/${sid}/habits/${shid}/pause`, { method: 'PATCH' }),
  resumeSprintHabit: (r: string, sid: string, shid: string) => req<void>(`${B}/${r}/sprints/${sid}/habits/${shid}/resume`, { method: 'PATCH' }),
  toggleHabitCheck: (r: string, sid: string, shid: string, date: string, isChecked: boolean) =>
    req<void>(`${B}/${r}/sprints/${sid}/habits/${shid}/check`, { method: 'PUT', body: JSON.stringify({ date, isChecked }) }),
  getScheduleHabits: (r: string, date: string) => req<ScheduleHabitDto[]>(`${B}/${r}/schedule/${date}/habits`),

  // Node subpoints (checklist templates)
  getNodeSubPoints: (r: string, nid: string) => req<NodeSubPointDto[]>(`${B}/${r}/nodes/${nid}/subpoints`),
  addNodeSubPoint: (r: string, nid: string, title: string) => req<NodeSubPointDto>(`${B}/${r}/nodes/${nid}/subpoints`, { method: 'POST', body: JSON.stringify({ title }) }),
  updateNodeSubPoint: (r: string, nid: string, spid: string, title: string) => req<void>(`${B}/${r}/nodes/${nid}/subpoints/${spid}`, { method: 'PATCH', body: JSON.stringify({ title }) }),
  deleteNodeSubPoint: (r: string, nid: string, spid: string) => req<void>(`${B}/${r}/nodes/${nid}/subpoints/${spid}`, { method: 'DELETE' }),
  getScheduleSubPoints: (r: string, date: string, nid: string) => req<ScheduleSubPointDto[]>(`${B}/${r}/schedule/${date}/subpoints/${nid}`),
  toggleScheduleSubPoint: (r: string, date: string, nid: string, spid: string, isChecked: boolean) => req<void>(`${B}/${r}/schedule/${date}/subpoints/${nid}/${spid}`, { method: 'PATCH', body: JSON.stringify({ isChecked }) }),

  // Tasks
  getTasks: (r: string, q?: { projectId?: string; completed?: boolean }) => {
    const qs = new URLSearchParams();
    if (q?.projectId) qs.set('projectId', q.projectId);
    if (q?.completed !== undefined) qs.set('completed', String(q.completed));
    const tail = qs.toString();
    return req<SingleTaskDto[]>(`${B}/${r}/tasks${tail ? `?${tail}` : ''}`);
  },
  createTask: (r: string, body: SaveTaskRequest) => req<SingleTaskDto>(`${B}/${r}/tasks`, { method: 'POST', body: JSON.stringify(body) }),
  updateTask: (r: string, tid: string, body: SaveTaskRequest) => req<SingleTaskDto>(`${B}/${r}/tasks/${tid}`, { method: 'PUT', body: JSON.stringify(body) }),
  /** The whole set of prerequisites; [] clears. Refused (400, with the loop spelled out) when it would make a cycle. */
  setTaskDependencies: (r: string, tid: string, dependsOnIds: string[]) => req<SingleTaskDto>(`${B}/${r}/tasks/${tid}/dependencies`, { method: 'PUT', body: JSON.stringify({ dependsOnIds }) }),
  // Task projects
  getTaskProjects: (r: string) => req<TaskProjectDto[]>(`${B}/${r}/task-projects`),
  createTaskProject: (r: string, body: SaveTaskProjectRequest) => req<TaskProjectDto>(`${B}/${r}/task-projects`, { method: 'POST', body: JSON.stringify(body) }),
  updateTaskProject: (r: string, pid: string, body: SaveTaskProjectRequest) => req<void>(`${B}/${r}/task-projects/${pid}`, { method: 'PUT', body: JSON.stringify(body) }),
  /** Tasks keep existing, unassigned. */
  deleteTaskProject: (r: string, pid: string) => req<void>(`${B}/${r}/task-projects/${pid}`, { method: 'DELETE' }),
  deleteTask: (r: string, tid: string) => req<void>(`${B}/${r}/tasks/${tid}`, { method: 'DELETE' }),
  completeTask: (r: string, tid: string, date: string) => req<void>(`${B}/${r}/tasks/${tid}/complete`, { method: 'PATCH', body: JSON.stringify({ date }) }),
  uncompleteTask: (r: string, tid: string) => req<void>(`${B}/${r}/tasks/${tid}/uncomplete`, { method: 'PATCH' }),
  delayTask: (r: string, tid: string) => req<void>(`${B}/${r}/tasks/${tid}/delay`, { method: 'PATCH' }),
  getScheduleTasks: (r: string, date: string) => req<ScheduleTaskDto[]>(`${B}/${r}/schedule/${date}/tasks`),

  // Custom Logs
  getCustomLogs: (r: string) => req<CustomLogDto[]>(`${B}/${r}/customlogs`),
  createCustomLog: (r: string, title: string, points: number, date: string, note?: string) =>
    req<CustomLogDto>(`${B}/${r}/customlogs`, { method: 'POST', body: JSON.stringify({ title, points, date, note }) }),
  deleteCustomLog: (r: string, id: string) => req<void>(`${B}/${r}/customlogs/${id}`, { method: 'DELETE' }),
  getScheduleCustomLogs: (r: string, date: string) => req<CustomLogDto[]>(`${B}/${r}/schedule/${date}/customlogs`),

  // Schedule Blocks
  getBlocks: (r: string) => req<ScheduleBlockDef[]>(`${B}/${r}/blocks`),
  createBlock: (r: string, name: string, scheduleTemplate?: string, mode?: ScheduleBlockMode) =>
    req<ScheduleBlockDef>(`${B}/${r}/blocks`, { method: 'POST', body: JSON.stringify({ name, scheduleTemplate, mode }) }),
  updateBlock: (r: string, bid: string, name: string, scheduleTemplate?: string, mode?: ScheduleBlockMode) =>
    req<void>(`${B}/${r}/blocks/${bid}`, { method: 'PUT', body: JSON.stringify({ name, scheduleTemplate, mode }) }),
  // The whole active set at once — anything left out goes inactive.
  setBlockItemsActive: (r: string, bid: string, activeNodeIds: string[]) =>
    req<void>(`${B}/${r}/blocks/${bid}/items/active`, { method: 'PUT', body: JSON.stringify({ activeNodeIds }) }),
  deleteBlock: (r: string, bid: string) => req<void>(`${B}/${r}/blocks/${bid}`, { method: 'DELETE' }),
  assignToBlock: (r: string, bid: string, nodeId: string) =>
    req<void>(`${B}/${r}/blocks/${bid}/items`, { method: 'POST', body: JSON.stringify({ nodeId, blockSortOrder: 0 }) }),
  removeFromBlock: (r: string, bid: string, nodeId: string) =>
    req<void>(`${B}/${r}/blocks/${bid}/items/${nodeId}`, { method: 'DELETE' }),
  reorderBlockItem: (r: string, bid: string, nodeId: string, direction: 'up' | 'down') =>
    req<void>(`${B}/${r}/blocks/${bid}/items/${nodeId}/reorder`, { method: 'PATCH', body: JSON.stringify({ direction }) }),
  batchReorderBlockItems: (r: string, bid: string, nodeIds: string[]) =>
    req<void>(`${B}/${r}/blocks/${bid}/items/reorder`, { method: 'PUT', body: JSON.stringify({ nodeIds }) }),

  // Sprint Goals
  getSprintGoals: (r: string, sid: string) => req<SprintGoalDto[]>(`${B}/${r}/sprints/${sid}/goals`),
  createSprintGoal: (r: string, sid: string, title: string, targetAmount: number, unit?: string, description?: string) =>
    req<SprintGoalDto>(`${B}/${r}/sprints/${sid}/goals`, { method: 'POST', body: JSON.stringify({ title, unit, targetAmount, description }) }),
  updateSprintGoal: (r: string, sid: string, gid: string, title: string, targetAmount: number, unit?: string, description?: string) =>
    req<void>(`${B}/${r}/sprints/${sid}/goals/${gid}`, { method: 'PUT', body: JSON.stringify({ title, unit, targetAmount, description }) }),
  deleteSprintGoal: (r: string, sid: string, gid: string) =>
    req<void>(`${B}/${r}/sprints/${sid}/goals/${gid}`, { method: 'DELETE' }),
  logSprintGoal: (r: string, sid: string, gid: string, date: string, amount: number) =>
    req<string>(`${B}/${r}/sprints/${sid}/goals/${gid}/log`, { method: 'POST', body: JSON.stringify({ date, amount }) }),
  deleteSprintGoalLog: (r: string, sid: string, gid: string, logId: string) =>
    req<void>(`${B}/${r}/sprints/${sid}/goals/${gid}/log/${logId}`, { method: 'DELETE' }),

  // Daily Notes (global 'red' / 'green' books)
  getNotes: (book: 'red' | 'green') => req<NoteDto[]>(`/api/notes/${book}`),
  // Notes v2 — flashcards (independent of the daily notes). Cards and prompts are mostly written by the
  // skills in chat; the tab reads them, fixes prompts, and runs the in-app flashcard review.
  getFlashcards: (book: 'red' | 'green', f: { date?: string; search?: string; withoutPrompts?: boolean } = {}) => {
    const q = new URLSearchParams({ limit: '5000', book });
    if (f.date) q.set('date', f.date);
    if (f.search) q.set('search', f.search);
    if (f.withoutPrompts) q.set('withoutPrompts', 'true');
    return req<FlashcardDto[]>(`/api/flashcards/?${q}`);
  },
  getFlashcard: (id: string) => req<FlashcardDto>(`/api/flashcards/${id}`),
  // Red and green are separate worlds: every set-level read takes the book.
  getFlashcardStats: (book: 'red' | 'green') => req<FlashcardStatsDto>(`/api/flashcards/stats?book=${book}`),
  getFlashcardMemory: (book: 'red' | 'green') => req<FlashcardMemoryDto>(`/api/flashcards/memory?book=${book}`),
  createFlashcard: (book: 'red' | 'green', content: string, entryDate?: string, prompts?: { question: string; answer: string }[]) =>
    req<FlashcardDto>('/api/flashcards/', { method: 'POST', body: JSON.stringify({ book, content, entryDate, prompts }) }),
  updateFlashcard: (id: string, content: string) =>
    req<FlashcardDto>(`/api/flashcards/${id}`, { method: 'PUT', body: JSON.stringify({ content }) }),
  deleteFlashcard: (id: string) => req<void>(`/api/flashcards/${id}`, { method: 'DELETE' }),
  addFlashcardPrompts: (id: string, prompts: { question: string; answer: string }[]) =>
    req<FlashcardPromptDto[]>(`/api/flashcards/${id}/prompts`, { method: 'POST', body: JSON.stringify({ prompts }) }),
  // PATCH semantics: omit a field to keep it. reset restarts the schedule (for a rewritten leech).
  updateFlashcardPrompt: (id: string, patch: { question?: string; answer?: string; state?: FlashcardPromptState; reset?: boolean }) =>
    req<FlashcardPromptDto>(`/api/flashcards/prompts/${id}`, { method: 'PUT', body: JSON.stringify(patch) }),
  deleteFlashcardPrompt: (id: string) => req<void>(`/api/flashcards/prompts/${id}`, { method: 'DELETE' }),
  // The flashcard review: start (or resume) today's capped queue, then record each self-graded answer.
  startFlashcardReview: (book: 'red' | 'green') =>
    req<FlashcardSessionDto>(`/api/flashcards/session?book=${book}`, { method: 'POST' }),
  recordFlashcardReview: (id: string, grade: FlashcardGrade, answer?: string, note?: string) =>
    req<FlashcardReviewResultDto>(`/api/flashcards/prompts/${id}/review`, { method: 'POST', body: JSON.stringify({ grade, answer, note }) }),

  // Articles (global reading library; Markdown or HTML body; marking read earns 3 pts/hour)
  getArticles: () => req<ArticleSummaryDto[]>('/api/articles'),
  getArticle: (id: string) => req<ArticleDto>(`/api/articles/${id}`),
  createArticle: (title: string, content: string, format: ArticleFormat, chatUrl: string, readMinutes?: number) =>
    req<ArticleDto>('/api/articles', { method: 'POST', body: JSON.stringify({ title, content, format, chatUrl, readMinutes }) }),
  updateArticle: (id: string, title: string, content: string, format: ArticleFormat, chatUrl: string, readMinutes?: number) =>
    req<ArticleDto>(`/api/articles/${id}`, { method: 'PUT', body: JSON.stringify({ title, content, format, chatUrl, readMinutes }) }),
  deleteArticle: (id: string) => req<void>(`/api/articles/${id}`, { method: 'DELETE' }),
  // Records the read date only — reading earns no points.
  markArticleRead: (id: string) =>
    req<ArticleDto>(`/api/articles/${id}/read`, { method: 'POST', body: JSON.stringify({}) }),
  markArticleUnread: (id: string) =>
    req<ArticleDto>(`/api/articles/${id}/unread`, { method: 'POST' }),

  // Self-contained HTML document (images inlined as data URIs) for an HTML-format article.
  // Fetched with the session so it stays behind sign-in; used both for the reader iframe
  // (srcdoc) and the "open in new tab" blob.
  getArticleHtml: async (id: string): Promise<string> => {
    const r = await fetch(`/api/articles/${id}/html`);
    if (!r.ok) throw new Error(`Article HTML fetch failed: ${r.status}`);
    return r.text();
  },
  // Upload one or more image files to an article (multipart). Returns the stored image list.
  uploadArticleImages: async (id: string, files: File[]): Promise<ArticleImageDto[]> => {
    const fd = new FormData();
    for (const f of files) fd.append('file', f, f.name);
    const r = await fetch(`/api/articles/${id}/images`, {
      method: 'POST',
      body: fd,
    });
    if (!r.ok) throw new Error(`Image upload failed: ${r.status} ${await r.text()}`);
    // Re-read the article to get the canonical, ordered image list.
    return (await req<ArticleDto>(`/api/articles/${id}`)).images;
  },
  deleteArticleImage: (id: string, name: string) =>
    req<void>(`/api/articles/${id}/images/${encodeURIComponent(name)}`, { method: 'DELETE' }),

  // Reading position: the fraction (0..1) of the article scrolled through plus the anchor naming
  // the exact spot ("index:offset" into the article's block elements, null when there is none).
  // Fire-and-forget: failures are ignored (losing a bookmark is not worth an error toast) and
  // `keepalive` lets the last save survive the tab being closed mid-article.
  saveArticleProgress: (id: string, progress: number, anchor: string | null): void => {
    void fetch(`/api/articles/${id}/progress`, {
      method: 'PUT',
      keepalive: true,
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ progress, anchor }),
    }).catch(() => {});
  },

  readingContext: () => req<{settings: ReadingSettings}>('/api/reading/context'),
  readingEditions: () => req<ReadingEdition[]>('/api/reading/editions'),
  readingEdition: (id: string) => req<ReadingDetail>(`/api/reading/editions/${id}`),
  readingMark: (id: string, isRead: boolean, expectedRevision: number) => req<ReadingEdition>(`/api/reading/editions/${id}/read`, {method: 'POST', body: JSON.stringify({isRead, expectedRevision})}),
  readingFeedback: (id: string, feedback: ReadingFeedback) => req<ReadingFeedback>(`/api/reading/evaluations/${id}/feedback`, {method: 'PATCH', body: JSON.stringify(feedback)}),
  readingSettings: (settings: ReadingSettings) => req<ReadingSettings>('/api/reading/settings', {method: 'PUT', body: JSON.stringify(settings)}),

  // Professional Newsletter (agent-published editions; the tab reads them and ticks them read)
  getNewsletters: () => req<NewsletterSummaryDto[]>('/api/newsletters'),
  getNewsletterCursor: () => req<NewsletterCursorDto>('/api/newsletters/cursor'),
  markNewsletterRead: (id: string) => req<NewsletterSummaryDto>(`/api/newsletters/${id}/read`, { method: 'POST' }),
  markNewsletterUnread: (id: string) => req<NewsletterSummaryDto>(`/api/newsletters/${id}/unread`, { method: 'POST' }),

  // The reader's ratings of stories (the newsletter agent reads them before it scores).
  getNewsletterRatings: () => req<NewsletterRatingDto[]>('/api/newsletters/ratings'),
  rateNewsletterStory: (body: RateNewsletterStoryRequest) =>
    req<NewsletterRatingDto>('/api/newsletters/ratings', { method: 'PUT', body: JSON.stringify(body) }),
  deleteNewsletterRating: (url: string) =>
    req<void>(`/api/newsletters/ratings?url=${encodeURIComponent(url)}`, { method: 'DELETE' }),

  // The edition as a document, fetched with the session so it can be framed or opened in a tab.
  getNewsletterHtml: async (id: string): Promise<string> => {
    const r = await fetch(`/api/newsletters/${id}/html`);
    if (!r.ok) throw new Error(`Newsletter fetch failed: ${r.status}`);
    return r.text();
  },

  // Stock Signals (the screener publishes over MCP; the tab reads, ticks days read, records decisions)
  getSignalRuns: (days = 90) => req<SignalRunSummaryDto[]>(`/api/signals?days=${days}`),
  getLatestSignalRun: () => req<SignalRunDto>('/api/signals/latest'),
  getSignalRun: (date: string) => req<SignalRunDto>(`/api/signals/${date}`),
  markSignalRunRead: (id: string) => req<SignalRunSummaryDto>(`/api/signals/${id}/read`, { method: 'POST' }),
  markSignalRunUnread: (id: string) => req<SignalRunSummaryDto>(`/api/signals/${id}/unread`, { method: 'POST' }),
  updateSignal: (id: string, body: { status?: string; notes?: string }) =>
    req<SignalDto>(`/api/signals/items/${id}`, { method: 'PATCH', body: JSON.stringify(body) }),

  // English vocabulary (global — entries are added and reviewed over MCP; the tab reads and prunes)
  getVocab: () => req<VocabEntryDto[]>('/api/vocab'),
  getVocabStats: () => req<VocabStatsDto>('/api/vocab/stats'),
  deleteVocabEntry: (id: string) => req<void>(`/api/vocab/${id}`, { method: 'DELETE' }),

  // Nutrition (global meal book — read and written straight from the tab)
  getMeals: (slot?: MealSlot) => req<MealDto[]>(`/api/meals${slot ? `?slot=${slot}` : ''}`),
  createMeal: (body: SaveMealRequest) => req<MealDto>('/api/meals', { method: 'POST', body: JSON.stringify(body) }),
  updateMeal: (id: string, body: SaveMealRequest) => req<MealDto>(`/api/meals/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  toggleMealFavorite: (id: string) => req<MealDto>(`/api/meals/${id}/favorite`, { method: 'PATCH' }),
  deleteMeal: (id: string) => req<void>(`/api/meals/${id}`, { method: 'DELETE' }),

  // The food log (global — what was eaten each day, with the day's totals). Newest day first.
  // Portfolio tab
  listPortfolios: () => req<PortfolioListItemDto[]>('/api/portfolio/portfolios'),
  getPortfolio: (id: string) => req<PortfolioDto>(`/api/portfolio/portfolios/${id}`),
  createPortfolio: (body: SavePortfolioRequest) => req<PortfolioDto>('/api/portfolio/portfolios', { method: 'POST', body: JSON.stringify(body) }),
  updatePortfolio: (id: string, body: SavePortfolioRequest) => req<PortfolioDto>(`/api/portfolio/portfolios/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deletePortfolio: (id: string) => req<void>(`/api/portfolio/portfolios/${id}?force=true`, { method: 'DELETE' }),
  getPortfolioPerformance: (id: string) => req<PortfolioPerformanceDto>(`/api/portfolio/portfolios/${id}/performance`),
  getPortfolioTransactions: (id: string) => req<PortfolioTransactionDto[]>(`/api/portfolio/portfolios/${id}/transactions`),
  addPortfolioTransaction: (id: string, body: SavePortfolioTransactionRequest) =>
    req<PortfolioTransactionDto>(`/api/portfolio/portfolios/${id}/transactions`, { method: 'POST', body: JSON.stringify(body) }),
  updatePortfolioTransaction: (txId: string, body: SavePortfolioTransactionRequest) =>
    req<PortfolioTransactionDto>(`/api/portfolio/transactions/${txId}`, { method: 'PUT', body: JSON.stringify(body) }),
  deletePortfolioTransaction: (txId: string) => req<void>(`/api/portfolio/transactions/${txId}`, { method: 'DELETE' }),
  searchInstruments: (q: string) => req<{ results: InstrumentSearchResult[]; note: string | null }>(`/api/portfolio/instruments/search?q=${encodeURIComponent(q)}`),
  getInstrument: (symbol: string, days = 0) => req<InstrumentDetailDto>(`/api/portfolio/instruments/${encodeURIComponent(symbol)}?days=${days}`),
  setInstrumentPrice: (symbol: string, price: number, date?: string) =>
    req<InstrumentDto>(`/api/portfolio/instruments/${encodeURIComponent(symbol)}/price`, { method: 'POST', body: JSON.stringify({ price, date }) }),
  getWatchlist: () => req<WatchlistItemDto[]>('/api/portfolio/watchlist'),
  addWatchlistItem: (body: SaveWatchlistRequest) => req<WatchlistItemDto>('/api/portfolio/watchlist', { method: 'POST', body: JSON.stringify(body) }),
  updateWatchlistItem: (id: string, body: SaveWatchlistRequest) => req<WatchlistItemDto>(`/api/portfolio/watchlist/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteWatchlistItem: (id: string) => req<void>(`/api/portfolio/watchlist/${id}`, { method: 'DELETE' }),
  refreshPortfolioPrices: () => req<PortfolioRefreshResult>('/api/portfolio/refresh', { method: 'POST' }),

  getFoodLog: (from: string, to: string) => req<FoodLogDayDto[]>(`/api/food-log?from=${from}&to=${to}`),
  createFoodLogEntry: (body: SaveFoodLogEntryRequest) => req<FoodLogEntryDto>('/api/food-log', { method: 'POST', body: JSON.stringify(body) }),
  updateFoodLogEntry: (id: string, body: SaveFoodLogEntryRequest) => req<FoodLogEntryDto>(`/api/food-log/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteFoodLogEntry: (id: string) => req<void>(`/api/food-log/${id}`, { method: 'DELETE' }),
  // Daily targets (maintenance calories, macro goals), each set effective from a date. Oldest first.
  getNutritionTargets: () => req<NutritionTargetDto[]>('/api/food-log/targets'),
  saveNutritionTargets: (body: NutritionTargetDto) => req<NutritionTargetDto>('/api/food-log/targets', { method: 'PUT', body: JSON.stringify(body) }),
  deleteNutritionTargets: (date: string) => req<void>(`/api/food-log/targets/${date}`, { method: 'DELETE' }),

  // The meal photo (optional, one per meal). The tab only ever reads it — photos are set and
  // removed over MCP. The bytes sit behind the same sign-in as everything else; they are
  // fetched and rendered from an object URL, which also lets a failed load be handled.
  fetchMealImageUrl: async (id: string): Promise<string> => {
    const r = await fetch(`/api/meals/${id}/image`);
    if (!r.ok) throw new Error(`Photo fetch failed: ${r.status}`);
    return URL.createObjectURL(await r.blob());
  },

  // Job scouting (global — one run per day, imported by the Finder pipeline over MCP)
  getJobRuns: () => req<JobRunSummaryDto[]>('/api/job-runs'),
  getLatestJobRun: () => req<JobRunDto>('/api/job-runs/latest'),
  getJobRun: (date: string) => req<JobRunDto>(`/api/job-runs/${date}`),

  // Record what happened to an application. PATCH semantics: only the fields
  // passed are written, so updating the status leaves the notes alone. Pass an
  // empty string to clear a field.
  updatePostingApplication: (id: string, patch: {
    applicationStatus?: string; appliedAt?: string; respondedAt?: string; applicationNotes?: string;
  }) => req<void>(`/api/job-runs/postings/${id}/application`, {
    method: 'PATCH', body: JSON.stringify(patch),
  }),

  // Tailored CV is binary (bytea), so fetch it and trigger a blob download, which
  // lets the file be named after the company.
  downloadPostingCv: async (id: string, filename: string) => {
    const r = await fetch(`/api/job-runs/postings/${id}/cv`);
    if (!r.ok) throw new Error(`CV download failed: ${r.status}`);
    const blob = await r.blob();
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = filename;
    document.body.appendChild(a); a.click(); a.remove();
    URL.revokeObjectURL(url);
  },

  // Courses (global — written by the authoring agent over MCP, read here). A course and a lesson
  // are addressed by slug and code rather than by id: they are what the URL shows, and they are
  // what the agent and the person both call things.
  getCourses: (status?: CourseStatus) =>
    req<CourseSummaryDto[]>(`/api/courses${status ? `?status=${status}` : ''}`),
  getCourse: (slug: string, depth: 'stages' | 'lessons' | 'full' = 'lessons') =>
    req<CourseDetailDto>(`/api/courses/${encodeURIComponent(slug)}?depth=${depth}`),
  getCourseLesson: (slug: string, code: string) =>
    req<LessonDetailDto>(`/api/courses/${encodeURIComponent(slug)}/lessons/${encodeURIComponent(code)}`),
  getCourseTimeline: (slug: string, limit = 50, cursor?: number) =>
    req<CourseEventDto[]>(`/api/courses/${encodeURIComponent(slug)}/timeline?limit=${limit}${cursor ? `&cursor=${cursor}` : ''}`),
  getCourseResume: (slug: string) =>
    req<CourseResumeDto>(`/api/courses/${encodeURIComponent(slug)}/resume`),

  setCourseStatus: (slug: string, status: CourseStatus) =>
    req<CourseDetailDto>(`/api/courses/${encodeURIComponent(slug)}/status`, {
      method: 'PATCH', body: JSON.stringify({ status }),
    }),
  // The tab confirms first and then sends force, which deletes a course even with submissions.
  deleteCourse: (slug: string) =>
    req<{ deleted: boolean; slug: string; stages: number; lessons: number; submissions: number }>(
      `/api/courses/${encodeURIComponent(slug)}?force=true`, { method: 'DELETE' }),
  // force completes a lesson whose required exercises are not all graded; the override is
  // recorded in the timeline, which is why the tab asks before sending it.
  setLessonStatus: (slug: string, code: string, status: LessonStatus, force?: boolean) =>
    req<LessonDetailDto>(`/api/courses/${encodeURIComponent(slug)}/lessons/${encodeURIComponent(code)}/status`, {
      method: 'PATCH', body: JSON.stringify({ status, force }),
    }),
  logCourseEvent: (slug: string, type: 'note', payload: unknown, lessonCode?: string) =>
    req<{ id: number; type: string; createdAt: string }>(`/api/courses/${encodeURIComponent(slug)}/events`, {
      method: 'POST', body: JSON.stringify({ type, payload, lessonCode }),
    }),

  // Experiences (global — written from the tab as readily as by an agent, so full CRUD here).
  getExperiences: (status?: ExperienceStatus) =>
    req<ExperienceDto[]>(`/api/experiences${status ? `?status=${status}` : ''}`),
  getExperienceCategories: () => req<{ category: string; count: number }[]>('/api/experiences/categories'),
  createExperience: (body: SaveExperienceRequest) =>
    req<ExperienceDto>('/api/experiences', { method: 'POST', body: JSON.stringify(body) }),
  // PUT replaces the whole experience — the form always sends every field.
  updateExperience: (id: string, body: SaveExperienceRequest) =>
    req<ExperienceDto>(`/api/experiences/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  setExperienceStatus: (id: string, status: ExperienceStatus) =>
    req<ExperienceDto>(`/api/experiences/${id}/status`, { method: 'PATCH', body: JSON.stringify({ status }) }),
  deleteExperience: (id: string) => req<void>(`/api/experiences/${id}`, { method: 'DELETE' }),

  // Pictures sit behind the sign-in; they are fetched as blobs and shown from object URLs,
  // and uploaded as multipart — several at once, the way a phone's photo picker hands them over.
  uploadExperienceImages: async (id: string, files: File[]): Promise<ExperienceDto> => {
    const fd = new FormData();
    for (const f of files) fd.append('file', f, f.name);
    const r = await fetch(`/api/experiences/${id}/images`, {
      method: 'POST',
      body: fd,
    });
    if (!r.ok) throw new Error(`Upload failed: ${r.status} ${await r.text()}`);
    return r.json();
  },
  fetchExperienceImageUrl: async (imageId: string): Promise<string> => {
    const r = await fetch(`/api/experiences/images/${imageId}`);
    if (!r.ok) throw new Error(`Picture fetch failed: ${r.status}`);
    return URL.createObjectURL(await r.blob());
  },
  updateExperienceImage: (imageId: string, patch: { caption?: string; sortOrder?: number }) =>
    req<ExperienceImageDto>(`/api/experiences/images/${imageId}`, { method: 'PATCH', body: JSON.stringify(patch) }),
  deleteExperienceImage: (imageId: string) =>
    req<void>(`/api/experiences/images/${imageId}`, { method: 'DELETE' }),
};
