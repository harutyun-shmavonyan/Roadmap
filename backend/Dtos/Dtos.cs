using System.Text.Json;

namespace Roadmap.Api.Dtos;

// --- Responses ---

public record RoadmapSummaryDto(Guid Id, string Name, string? Description, DateTime CreatedAt);
public record RoadmapTreeDto(Guid Id, string Name, string? Description, List<NodeDto> Roots);

public record NodeDto(
    Guid Id, Guid? ParentId, string Title, bool IsActionable, string Status,
    string? Unit, double? TotalSize, double? UnitsPerHour, double? PointsPerUnit,
    string? ScheduleTemplate, int SortOrder,
    Guid? ScheduleBlockId, int BlockSortOrder,
    List<CategoryLinkDto> CategoryLinks, List<NodeDto> Children,
    bool IsChecklist = false
);

public record CategoryLinkDto(Guid LinkId, Guid CategoryId, string CategoryTitle);

// --- Node SubPoints (checklist subpoints attached to a node) ---
public record NodeSubPointDto(Guid Id, string Title, int SortOrder);
public record ScheduleSubPointDto(Guid Id, string Title, int SortOrder, bool IsChecked);
public record CreateNodeSubPointRequest(string Title);
public record UpdateNodeSubPointRequest(string Title);
public record ToggleNodeSubPointRequest(bool IsChecked);

public record DayPlanDto(
    Guid Id, Guid RoadmapId, string Date, string? Notes,
    List<DayPlanEntryDto> Entries, SprintDto? ActiveSprint
);

public record DayPlanEntryDto(
    Guid Id, Guid NodeId, string NodeTitle, string NodePath, string? Unit,
    int StartMinute, int DurationMinutes, string? Note, int? ActualMinutes
);

public record ActionableItemDto(
    Guid Id, string Title, string Path, string Status,
    string? Unit, double? TotalSize, double? UnitsPerHour, double? PointsPerUnit,
    double TotalLogged, string? ScheduleTemplate
);

/// <summary>
/// One thing occupying the day's calendar. Normally an item — <c>NodeId</c> set, log straight to
/// it. For a pool block it is the *block*: <c>NodeId</c> is null, <c>BlockId</c> and
/// <c>PoolItems</c> are set, the figures are the pool's (average rate, summed progress), and the
/// exact item is chosen from <c>PoolItems</c> when logging.
/// </summary>
public record ScheduleBlockDto(
    Guid? NodeId, string NodeTitle, string NodePath, string? Unit,
    double? UnitsPerHour, double PlannedUnits,
    int StartMinute, int DurationMinutes,
    double TotalLogged, double? TotalSize, double CompletionPercent,
    double? PointsPerUnit,
    bool IsChecklist = false,
    Guid? BlockId = null,
    List<ScheduleBlockOptionDto>? PoolItems = null,
    /// <summary>
    /// Weighted sprints only: what one unit (one hour for a pool) is worth *today* after the
    /// day's budget is re-split by commitment progress. Null on Fixed sprints — use
    /// <see cref="PointsPerUnit"/> as always.
    /// </summary>
    double? EffectivePointsPerUnit = null,
    /// <summary>Weighted sprints only: today's price as a percent of the item's nominal
    /// rate — 112 means a unit is worth 12% more than usual today, 92 less, 100 neutral.</summary>
    double? PricePercent = null
);

/// <summary>One candidate inside a pool block's session — what the log picker offers.</summary>
public record ScheduleBlockOptionDto(
    Guid NodeId, string Title, string Path, string? Unit,
    double? TotalSize, double TotalLogged, double? UnitsPerHour, double? PointsPerUnit,
    bool IsChecklist
);

public record SprintDto(Guid Id, string Name, string StartDate, string EndDate, bool IsOpen, bool IsStarted, string? RelaxDays,
    /// <summary>"Fixed" or "Weighted" — how this sprint prices earned points.</summary>
    string ScoringMode = "Fixed");

public record SprintPlanEntryDto(Guid? NodeId, Guid? BlockId, string NodeTitle, string Date, int StartMinute, int DurationMinutes, double PlannedUnits);

/// <summary>A committed item's coefficient on a Weighted sprint day, and what one of its units is worth at it.</summary>
public record ItemPriceDto(double PricePercent, double EffectivePointsPerUnit);

public record WorkLogDto(Guid Id, Guid NodeId, string NodeTitle, string Date, double Amount, string? Unit, string? Note);

/// <summary>Full log history for a single item.</summary>
public record WorkLogHistoryDto(Guid NodeId, string NodeTitle, string? Unit, List<WorkLogHistoryEntryDto> Entries);
public record WorkLogHistoryEntryDto(Guid Id, string Date, double Amount, string? Note, string? SprintName);

public record StatusChangeDto(Guid Id, Guid NodeId, string NodeTitle, string OldStatus, string NewStatus, string Trigger, string ChangedAt);

// --- Performance (sprint-scoped, all based on sprint plan + sprint work logs) ---

/// <summary>
/// One day of the sprint's overall progress: points earned and points due, each to date, and each
/// as a percentage of <b>the whole sprint's plan</b>. That single denominator is what makes the
/// two readings comparable — <see cref="PlannedPercent"/> reaches 100 on the last day and carries
/// the shape of the plan, and <see cref="EarnedPercent"/> is measured against the same yardstick,
/// so the gap between them is the shortfall.
/// </summary>
/// <remarks>
/// The four earned figures are the same total split by where it came from, and they add back up
/// to <see cref="CumulativeEarned"/> exactly: <b>Schedule</b> is work logged against the plan,
/// items and pools alike; <b>Goals</b> is sprint-goal amounts plus the bonus for reaching one;
/// <b>Habits</b> is ±2 a day and is often negative; <b>Other</b> is completed tasks and custom
/// logs, which are earned but were never planned.
/// </remarks>
public record DailyProgressDto(string Date, double CumulativeEarned, double CumulativePlanned,
    double EarnedPercent, double PlannedPercent,
    double EarnedSchedule, double EarnedGoals, double EarnedHabits, double EarnedOther,
    bool IsFuture);

public record PerformanceSummaryDto(
    List<PerformanceItemDto> Items,
    double TotalPlannedPoints,
    double TotalEarnedPoints,
    List<DailyPointsDto> DailyPoints,
    // Earned and due to date, per day, both over the sprint's whole plan — "overall progress".
    List<DailyProgressDto> DailyProgress,
    List<CompletedTaskDto> CompletedTasks,
    List<CustomLogDto> CustomLogs,
    List<CategoryTimeDto> CategoryBreakdown,
    List<SprintGoalDto> SprintGoals,
    /// <summary>Total flat bonus earned for sprint goals reached. Earned, never planned.</summary>
    double GoalBonusPoints = 0,
    /// <summary>"Fixed" or "Weighted" — how this sprint's earned figures were priced.</summary>
    string ScoringMode = "Fixed",
    /// <summary>The sprint's experiences schedule, week by week — see <c>SprintExperiences</c>.</summary>
    SprintExperienceScheduleDto? Experiences = null,
    /// <summary>The sprint's network schedule — a new person each week, see <c>SprintNetwork</c>.</summary>
    SprintExperienceScheduleDto? Network = null
);

// --- Sprint experiences schedule (at least 2 a week, required to start a sprint) ---
public record SprintExperienceRefDto(Guid Id, string Title, string? Category, string Status, string Date,
    string? EndDate = null);

/// <summary>One Monday–Sunday week clipped to the sprint. Met = Scheduled ≥ Required.</summary>
public record SprintExperienceWeekDto(string WeekStart, string From, string To, int Days,
    int Required, int Scheduled, int Done, bool Met, List<SprintExperienceRefDto> Experiences,
    int EarnedPoints = 0);

/// <summary>Ready = every week met — the condition for Start Sprint.</summary>
public record SprintExperienceScheduleDto(int PerWeek, int Required, int Scheduled, int Done, bool Ready,
    List<SprintExperienceWeekDto> Weeks, int PointsPerDone = 0, int EarnedPoints = 0);

/// <summary>
/// Per-item performance within a sprint.
/// PlannedUnits: the sprint's frozen commitment for this item — unmoved by how fast or slow you
///   actually went. Zero for bonus items, which were never committed to.
/// DoneUnits: only work logged within sprint dates (from WorkLogs with matching SprintId).
/// DailyCumulative: day-by-day sprint-local progress — actual and ideal both start at 0%.
/// IsBonus: worked on but never committed to — the queue only reached it because you got ahead.
///   Earns points, owes none, and is kept out of the "completing this sprint" list.
/// </summary>
public record PerformanceItemDto(
    Guid NodeId, string Title, string? Unit,
    double? TotalSize, double? UnitsPerHour, double? PointsPerUnit,
    int ScheduledSessions, double PlannedUnits, double DoneUnits,
    double PlannedPoints, double EarnedPoints,
    double TotalMinutes,
    bool WillComplete, string? ProjectedCompletionDate,
    List<DailyCumulativeDto> DailyCumulative,
    bool IsNodeCompleted,
    bool IsBonus = false,
    /// <summary>
    /// This row is a pool block, not an item: NodeId is the block's id, the planned figures are
    /// the block's commitment, and the done figures are everything its members took. The items
    /// themselves are in <see cref="PoolItems"/> — planned is meaningless per item there, since
    /// the sprint never committed to any one of them.
    /// </summary>
    bool IsPool = false,
    List<PerformanceItemDto>? PoolItems = null
);

/// <summary>
/// CumulativePercent = cumulative done / total planned for this item in the sprint (0-100 scale).
/// IdealPercent = cumulative planned / total planned for this item in the sprint (0-100 scale).
/// Both start at 0 on day 1.
/// </summary>
public record DailyCumulativeDto(string Date, double CumulativePercent, double IdealPercent);

public record DailyPointsDto(string Date, double Points);

// --- Requests ---

public record CreateRoadmapRequest(string Name, string? Description);

public record CreateNodeRequest(Guid? ParentId, string Title, bool IsActionable, int SortOrder = 0,
    string? Unit = null, double? TotalSize = null, double? UnitsPerHour = null,
    double? PointsPerUnit = null, string? ScheduleTemplate = null, bool IsChecklist = false);

public record UpdateNodeRequest(string Title, bool IsActionable, int SortOrder,
    string? Unit = null, double? TotalSize = null, double? UnitsPerHour = null,
    double? PointsPerUnit = null, string? ScheduleTemplate = null, bool IsChecklist = false);

public record UpdateNodeStatusRequest(string Status);
public record MoveNodeRequest(Guid? NewParentId, int SortOrder);
public record ReorderNodeRequest(string Direction);
public record AddCategoryLinkRequest(Guid CategoryId);
public record CreateDayPlanEntryRequest(Guid NodeId, int StartMinute, int DurationMinutes = 60, string? Note = null);
public record UpdateDayPlanEntryRequest(int StartMinute, int DurationMinutes, string? Note, int? ActualMinutes);
public record UpdateDayPlanNotesRequest(string? Notes);
public record CreateSprintRequest(string Name, string StartDate, string EndDate,
    /// <summary>"Fixed" (default) or "Weighted". Decided at creation and not editable after.</summary>
    string? ScoringMode = null);
public record UpdateSprintRequest(string Name, string StartDate, string EndDate);
public record LogWorkRequest(Guid NodeId, string Date, double Amount, string? Note = null);
public record UpdateWorkLogRequest(double Amount, string? Note);

// --- Week Plan (sprint-scoped) ---
public record WeekPlanDto(
    Guid Id, Guid RoadmapId, string WeekStart, bool IsClosed, string? Notes,
    List<WeekScheduledItemDto> ScheduledItems,
    List<WeekPlanGoalDto> CustomGoals,
    List<CompletedTaskDto> CompletedTasks,
    List<CustomLogDto> CustomLogs,
    SprintDto ActiveSprint,
    List<SprintGoalDto> SprintGoals,
    SprintExperienceWeekDto? Experiences = null,
    SprintExperienceWeekDto? Network = null
);

public record CompletedTaskDto(Guid Id, string Title, string Priority, double EstimatedHours, double Points, string CompletedDate);

public record WeekScheduledItemDto(
    Guid NodeId, string Title, string? Unit, double? UnitsPerHour,
    int SessionsThisWeek, double PlannedUnits, double LoggedUnits,
    double? TotalSize, double TotalLogged, bool WillCompleteThisSprint, string? ProjectedCompletionDate,
    bool IsNodeCompleted = false
);

public record WeekPlanGoalDto(
    Guid Id, string Title, string? TargetDescription,
    double? TargetAmount, double? ResultAmount, string? ResultNote,
    bool IsCompleted, int SortOrder,
    Guid? SprintGoalId, string? SprintGoalTitle, double? SprintGoalTarget, double? SprintGoalLogged, string? SprintGoalUnit
);

public record CreateWeekPlanGoalRequest(string Title, string? TargetDescription = null, double? TargetAmount = null, Guid? SprintGoalId = null);
public record UpdateWeekPlanGoalRequest(string Title, string? TargetDescription, double? TargetAmount, double? ResultAmount, string? ResultNote, bool IsCompleted);
public record CloseWeekPlanRequest(string? Notes);

// --- Habits ---
public record HabitDto(Guid Id, string Name, DateTime CreatedAt);
public record SprintHabitDto(Guid SprintHabitId, Guid HabitId, string Name, bool IsPaused, int CurrentStreak, int BestStreak, bool IsFormed, List<HabitCheckDto> Checks);
public record HabitCheckDto(string Date, bool IsChecked);
public record CreateHabitRequest(string Name);
public record AddSprintHabitRequest(Guid HabitId);
public record ToggleHabitCheckRequest(string Date, bool IsChecked);

/// <summary>Schedule-page view: habits for a specific date within a sprint.</summary>
public record ScheduleHabitDto(Guid SprintHabitId, Guid HabitId, string Name, bool IsCheckedToday, int CurrentStreak, bool IsFormed);

// --- Single Tasks ---
/// <summary>The project a task is filed under, as it rides on the task: enough to label and colour it.</summary>
public record TaskProjectRefDto(Guid Id, string Name, string Color);
/// <summary>Another task named from this one — a prerequisite or a dependent — with the one fact that matters: is it done.</summary>
public record TaskRefDto(Guid Id, string Title, bool IsCompleted);
/// <summary>
/// DependsOn are the tasks this one waits on; Dependents the tasks waiting on it. IsBlocked is
/// true while any prerequisite is unfinished — the day's schedule skips a blocked task.
/// </summary>
public record SingleTaskDto(Guid Id, string Title, string Priority, double EstimatedHours, string? Weekdays,
    string StartDate, string? DueDate, string? DelayedUntil, bool IsCompleted, string? CompletedDate, double Points,
    TaskProjectRefDto? Project, List<TaskRefDto> DependsOn, List<TaskRefDto> Dependents, bool IsBlocked);
public record CreateSingleTaskRequest(string Title, string Priority, double EstimatedHours, string? Weekdays, string StartDate, string? DueDate,
    Guid? ProjectId = null, List<Guid>? DependsOnIds = null);
/// <summary>PUT replaces the task's fields (ProjectId null = unassigned). DependsOnIds null leaves the prerequisites alone; a list replaces them.</summary>
public record UpdateSingleTaskRequest(string Title, string Priority, double EstimatedHours, string? Weekdays, string StartDate, string? DueDate,
    Guid? ProjectId = null, List<Guid>? DependsOnIds = null);
public record SetTaskDependenciesRequest(List<Guid>? DependsOnIds);
public record ScheduleTaskDto(Guid Id, string Title, string Priority, double EstimatedHours, double Points, bool IsCompleted, string? DueDate, bool IsOverdue,
    TaskProjectRefDto? Project);
public record CompleteTaskRequest(string Date);

// --- Task projects ---
/// <summary>Counts are of this project's tasks: open (not done), done, and blocked (open with an unfinished prerequisite — a subset of open).</summary>
public record TaskProjectDto(Guid Id, string Name, string Color, int OpenCount, int DoneCount, int BlockedCount, string CreatedAt);
public record CreateTaskProjectRequest(string Name, string? Color);
public record UpdateTaskProjectRequest(string Name, string? Color);

// --- Custom Logs ---
public record CustomLogDto(Guid Id, string Title, double Points, string Date, string? Note);
public record CreateCustomLogRequest(string Title, double Points, string Date, string? Note);

// --- Schedule Blocks ---
// Mode is "Queue" (items take the slot one after another, in order) or "Pool" (the block takes
// the slot; its active items are interchangeable candidates).
public record ScheduleBlockDefDto(Guid Id, string Name, string? ScheduleTemplate, int SortOrder, string Mode, List<ScheduleBlockItemDto> Items);
public record ScheduleBlockItemDto(Guid NodeId, string Title, string? Unit, double? TotalSize, double? UnitsPerHour, string Status, int BlockSortOrder, bool IsActiveInBlock);
public record CreateScheduleBlockRequest(string Name, string? ScheduleTemplate, string? Mode = null);
public record UpdateScheduleBlockRequest(string Name, string? ScheduleTemplate, string? Mode = null);
/// <summary>The full set of items that should be active in a pool block — anything absent goes inactive.</summary>
public record SetBlockItemsActiveRequest(List<Guid> ActiveNodeIds);
public record AssignToBlockRequest(Guid NodeId, int BlockSortOrder);
public record BatchReorderRequest(List<Guid> NodeIds);
public record CategoryTimeDto(string CategoryName, double TotalMinutes, double TotalPoints, int Depth, List<CategoryTimeDto> Children);

// --- Notes (daily notes per book) ---
public record NoteDto(string Book, int DayNumber, string EntryDate, string Content, DateTime CreatedAt, DateTime UpdatedAt);
public record UpdateNoteRequest(string? Content, string? EntryDate);

// --- Notes v2: flashcards (independent of the daily notes; see FlashcardLogic) ---
public record FlashcardPromptReviewDto(DateTime ReviewedAt, string Grade, int ElapsedDays, double Retrievability,
    double StabilityBefore, double StabilityAfter, double DifficultyBefore, double DifficultyAfter,
    bool WasRelearning, string? Answer, string? Note);
// retrievability is the predicted recall today; stability is in days (the interval at 90% recall).
public record FlashcardPromptDto(Guid Id, Guid FlashcardId, string Book, string EntryDate,
    string Question, string Answer, int SortOrder, string State, double Difficulty, double Stability,
    double Retrievability, string DueOn, bool IsDue, bool Relearning, int Lapses, int Reviews,
    DateTime LastReviewedAt, DateTime CreatedAt, List<FlashcardPromptReviewDto> ReviewHistory);
// A card is one note. A list returns cards with counts and an empty Prompts list; a single card carries its prompts.
public record FlashcardDto(Guid Id, string Book, string EntryDate, string Content,
    int PromptCount, int Due, int Parked, int Suspended, string? NextDueOn, DateTime CreatedAt, DateTime UpdatedAt,
    List<FlashcardPromptDto> Prompts);
public record FlashcardPromptInput(string Question, string Answer);
// One note = one card: every create makes a new card. entryDate defaults to today (Asia/Yerevan).
// backfill (any card older than today) dates the exposure to the card and spreads first reviews.
public record CreateFlashcardRequest(string Book, string Content, string? EntryDate, List<FlashcardPromptInput>? Prompts, bool? Backfill);
public record UpdateFlashcardRequest(string Content);
public record AddFlashcardPromptsRequest(List<FlashcardPromptInput> Prompts, bool? Backfill);
// Split one card into several (e.g. a day that held several notes). Every prompt of the card must be
// assigned to exactly one part; prompts move with their schedule and review history.
public record FlashcardSplitPart(string Content, List<Guid>? PromptIds);
public record SplitFlashcardRequest(List<FlashcardSplitPart> Parts);
// PATCH semantics: null keeps the stored value. state is Active | Parked | Suspended. reset restarts the schedule.
public record UpdateFlashcardPromptRequest(string? Question, string? Answer, string? State, bool? Reset);
// grade is again | hard | good | easy; answer "O" = declared known.
public record RecordFlashcardReviewRequest(string Grade, string? Answer, string? Note);
public record FlashcardReviewResultDto(FlashcardPromptDto Prompt, string Grade, bool Passed, double RetrievabilityBefore,
    int ElapsedDays, int IntervalDays, bool Leech, int AskedToday, int Remaining, int DailyCap);
// Today's queue. remaining = dailyCap - askedToday; overflow = due prompts that did not fit; parkedNow = how
// many of those were parked by this call; unparked = parked prompts pulled back in because there were spare slots.
public record FlashcardSessionDto(string Date, int DailyCap, int AskedToday, int Remaining, int DueTotal, int Returned,
    int Overflow, int ParkedNow, int Unparked, int ParkedTotal, double CarryCapacityPerDay, double DesiredRetention,
    List<FlashcardPromptDto> Prompts);
public record DayLoadDto(string Date, int Due);
// The memory history behind the Notes v2 dashboard: per prompt only what the forgetting curve needs to rebuild its
// state on any past day — first exposure (date + starting stability) and each review's date and resulting
// stability — so the tab can draw recall as it was N days ago on the client (same curve as Fsrs.Retrievability).
public record FlashcardMemoryReviewDto(string Date, double StabilityAfter);
public record FlashcardMemoryPointDto(string Book, string State, double Stability, int ElapsedDays,
    string Exposure, double InitialStability, List<FlashcardMemoryReviewDto> Reviews);
public record FlashcardMemoryDto(string Today, double DesiredRetention, List<FlashcardMemoryPointDto> Prompts);
public record FlashcardStatsDto(int Flashcards, int FlashcardsWithPrompts, int FlashcardsWithoutPrompts, int Prompts,
    int Active, int Parked, int Suspended, int Leeches, int DueToday, int AskedToday, int DailyCap, int Remaining,
    double CarryCapacityPerDay, double DesiredRetention, int ReviewsAllTime, int ReviewsLast7Days,
    double? TrueRetention30d, int Lapses, double AverageStability, List<DayLoadDto> UpcomingLoad);

// --- Articles (global reading library; Markdown or HTML body; reading earns no points) ---
public record ArticleImageDto(string Name, string ContentType, int SortOrder);
public record ArticleSummaryDto(Guid Id, string Title, string Format, int ReadMinutes,
    bool IsRead, string? ReadOn, int SortOrder, int ImageCount, double ReadProgress, DateTime CreatedAt, DateTime UpdatedAt);
public record ArticleDto(Guid Id, string Title, string Format, string Content, int ReadMinutes,
    bool IsRead, string? ReadOn, int SortOrder, IReadOnlyList<ArticleImageDto> Images, string? ChatUrl,
    double ReadProgress, string? ReadAnchor, DateTime CreatedAt, DateTime UpdatedAt);
// readMinutes optional on create — auto-estimated from word count (~200 wpm) when omitted.
// format is "markdown" (default) or "html"; HTML bodies reference uploaded images via {{img:NAME}}.
// chatUrl is an optional link back to the conversation that produced the article.
public record CreateArticleRequest(string Title, string? Content, int? ReadMinutes, string? Format, string? ChatUrl);
public record UpdateArticleRequest(string? Title, string? Content, int? ReadMinutes, string? Format, string? ChatUrl);
// date defaults to today (Asia/Yerevan). Reading records a date only — nothing is credited.
public record MarkArticleReadRequest(string? Date);
// Reading position: the fraction (0..1) of the article scrolled through, clamped server-side, plus
// the exact spot as an "index:offset" anchor into the article's block elements (null when the
// reader has none — the fraction is then the only bookmark).
public record UpdateArticleProgressRequest(double Progress, string? Anchor);

// --- Professional Newsletter (agent-published HTML editions, one per day, 14-day window) ---
public record NewsletterSummaryDto(Guid Id, string IssueDate, string Title, string CoveredFrom,
    DateTime CoveredUntil, int ItemCount, bool IsRead, string? ReadOn, DateTime CreatedAt, DateTime UpdatedAt);
/// <summary>Where the next run picks up, and the shape of the window it should cover.</summary>
public record NewsletterCursorDto(string? LastReadDate, string? LatestIssueDate, DateTime Since,
    string SinceDate, int WindowDays, bool CappedToMaxWindow, int MaxWindowDays, int RetentionDays,
    int UnreadCount, int IssueCount, string Anchor);
// html is the whole edition as one self-contained document. issueDate defaults to today
// (Asia/Yerevan) and replaces that day's edition; coveredFrom/coveredUntil default to the cursor
// window and now, so a well-behaved agent only has to send the HTML.
public record PublishNewsletterRequest(string? Html, string? IssueDate, string? Title,
    string? CoveredFrom, DateTime? CoveredUntil, int? ItemCount);

// --- Sprint Goals ---
public record SprintGoalDto(Guid Id, string Title, string? Unit, double TargetAmount, string? Description, int SortOrder, double LoggedAmount);
public record CreateSprintGoalRequest(string Title, string? Unit, double TargetAmount, string? Description);
public record UpdateSprintGoalRequest(string Title, string? Unit, double TargetAmount, string? Description);
public record LogSprintGoalRequest(string Date, double Amount);

// --- English vocabulary (words / idioms / phrasal verbs, SM-2 scheduled) ---
public record VocabReviewDto(DateTime ReviewedAt, int Grade, string? PromptType, string? Answer, string? Note,
    int IntervalBefore, int IntervalAfter, double EaseBefore, double EaseAfter);

public record VocabEntryDto(Guid Id, string Term, string Kind, string Definition, string? GlossHy, string? GlossRu,
    string Frequency, string Register, List<string> Examples, List<string> Collocations, List<string> Synonyms,
    string? MemoryHook, string? SourceContext, string? Notes,
    int Repetitions, double EaseFactor, int IntervalDays, string DueOn, DateTime? LastReviewedAt,
    int Lapses, int TotalReviews, string Strength, bool IsDue, DateTime CreatedAt,
    List<VocabReviewDto> Reviews);

public record VocabStatsDto(int Total, int DueToday, int New, int Learning, int Young, int Mature,
    int ReviewsAllTime, int ReviewsLast7Days, double AverageEase, int Lapses);

// --- Job scouting (postings imported from the Finder pipeline, one run per day) ---
// One gap keeping the tailored CV below a perfect fit. Points = how much closing it adds toward 100.
public record CvFitGapDto(string Label, int Points, string? Note);

// The gap breakdown is stored as raw JSON text on the posting. Parse it leniently into the
// typed DTO list (sorted highest-impact first), so bad/empty JSON is just "no gaps", never a 500.
public static class CvFitGapsJson
{
    private static readonly System.Text.Json.JsonSerializerOptions Opts =
        new(System.Text.Json.JsonSerializerDefaults.Web);

    public static List<CvFitGapDto> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var gaps = System.Text.Json.JsonSerializer.Deserialize<List<CvFitGapDto>>(json, Opts);
            return gaps is null
                ? []
                : [.. gaps.Where(g => !string.IsNullOrWhiteSpace(g.Label)).OrderByDescending(g => g.Points)];
        }
        catch (System.Text.Json.JsonException) { return []; }
    }
}

public record JobPostingDto(Guid Id, string Title, string Company, string Url, string Source,
    string? Location, string? PostedAt, string Description, string Bucket,
    string? SeniorityClass, int AiKeywordHits, List<string> GeoHints, List<string> Queries,
    double? Score, string? Reasoning, int SortOrder,
    // HasCv drives the "Download CV" button; the PDF bytes are served separately
    // (GET /api/job-runs/postings/{id}/cv) so they never bloat the list JSON.
    bool HasCv, string? CvChangeList,
    // CV-vs-JD fit score (0–100) and the gap breakdown (highest-impact first).
    int? CvFitScore, List<CvFitGapDto> CvFitGaps,
    // Application outcome, so the tab can show what happened and later analysis
    // can ask which sources and scores actually convert.
    string? ApplicationStatus, string? AppliedAt, string? RespondedAt, string? ApplicationNotes);

// PATCH body for a posting's application outcome. Every field is optional; only
// the ones present are written, so the UI can update just the status without
// clearing the notes. Send an empty string to clear a field.
public record UpdateApplicationRequest(
    string? ApplicationStatus, string? AppliedAt, string? RespondedAt, string? ApplicationNotes);

public record JobRunSummaryDto(Guid Id, string RunDate, List<string> Queries, int MaxAgeDays,
    int RawCount, int PostingCount, DateTime CreatedAt);

public record JobRunDto(Guid Id, string RunDate, List<string> Queries, int MaxAgeDays,
    int RawCount, DateTime CreatedAt, List<JobPostingDto> Postings);

// --- Nutrition (meals worth keeping, one row per meal) ---
// HasImage/ImageUpdatedAt describe the photo without carrying it: the bytes are fetched
// separately from /api/meals/{id}/image, and ImageUpdatedAt doubles as the cache key so a
// replaced photo shows up immediately.
public record MealDto(Guid Id, string Slot, string Name, string? Summary,
    List<string> Ingredients, List<string> Steps,
    int? Calories, int? ProteinG, int? CarbsG, int? FatG, int? PrepMinutes,
    List<string> Tags, bool IsFavorite, int SortOrder,
    bool HasImage, string? ImageContentType, DateTime? ImageUpdatedAt,
    DateTime CreatedAt, DateTime UpdatedAt);

// Create and update share a shape: the update replaces the whole meal, so a PUT with a
// missing list clears it. Slot defaults to breakfast when omitted.
public record SaveMealRequest(string? Slot, string Name, string? Summary,
    List<string>? Ingredients, List<string>? Steps,
    int? Calories, int? ProteinG, int? CarbsG, int? FatG, int? PrepMinutes,
    List<string>? Tags, bool? IsFavorite);

// ===== Food log (global — what was actually eaten, day by day, beside the meal book) =====

/// <summary>Calories and macros summed over some entries; null when none of them knew the figure.</summary>
public record MacroTotals(double? Calories, double? ProteinG, double? CarbsG, double? FatG);

/// <summary>
/// One logged entry. The macros are per serving (as stored); <see cref="Totals"/> is them times
/// <see cref="Servings"/>, the figure the day adds up.
/// </summary>
public record FoodLogEntryDto(Guid Id, string Date, string Slot, Guid? MealId, string Name, double Servings,
    double? Calories, double? ProteinG, double? CarbsG, double? FatG, MacroTotals Totals,
    bool MissingMacros, string? Note, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>
/// One day of the log: every entry, in slot order, and the day's totals. <see cref="IncompleteEntries"/>
/// counts the entries with any macro unknown, so a day with gaps reads as incomplete rather than light.
/// </summary>
public record FoodLogDayDto(string Date, MacroTotals Totals, int EntryCount, int IncompleteEntries,
    List<FoodLogEntryDto> Entries, MacroTotals? Target = null);

/// <summary>Targets in effect from <see cref="EffectiveFrom"/> until the next set; Calories is maintenance.</summary>
public record NutritionTargetDto(string EffectiveFrom, double? Calories, double? ProteinG, double? CarbsG, double? FatG);

/// <summary>Set the targets from a date (default today). A null figure means "no target for this".</summary>
public record SaveNutritionTargetRequest(string? EffectiveFrom, double? Calories, double? ProteinG, double? CarbsG, double? FatG);

/// <summary>Create or replace an entry. Date is yyyy-MM-dd (defaults to today); macros are per serving.</summary>
public record SaveFoodLogEntryRequest(string? Date, string? Slot, Guid? MealId, string? Name, double? Servings,
    double? Calories, double? ProteinG, double? CarbsG, double? FatG, string? Note);

// ===== Experiences (global — the plan of things to do, and the record of things done) =====

/// <summary>A picture's metadata. The bytes come from /api/experiences/images/{id}.</summary>
public record ExperienceImageDto(Guid Id, string ContentType, string? Caption, string? FileName,
    int SortOrder, DateTime CreatedAt);

/// <summary>Dates are "yyyy-MM-dd" strings, status is "planned" | "done".</summary>
public record ExperienceDto(Guid Id, string Title, string? Category, List<string> Tags, string Status,
    string? Location, string? StartDate, string? EndDate, string? DescriptionMd, List<ExperienceImageDto> Images,
    DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>
/// A whole experience, as the tab's form sends it: PUT replaces, so a missing field clears.
/// (The MCP tools patch instead — an assistant rarely restates what it is not changing.)
/// </summary>
public record SaveExperienceRequest(string? Title, string? Category, string? Status, string? Location,
    string? StartDate, string? EndDate, string? DescriptionMd, List<string>? Tags = null);

public record SetExperienceStatusRequest(string? Status);
public record UpdateExperienceImageRequest(string? Caption, int? SortOrder);

// --- Stock Signals (screener runs: one per trading day; each signal carries the rule's evidence, its thesis,
// the triage verdict written later, and the reader's decision) ---
public record SignalRunSummaryDto(Guid Id, string RunDate, string Status, bool IsTradingDay, string Summary,
    int SignalCount, int WatchCount, bool IsRead, string? ReadOn, DateTime PublishedAt, string? GitSha);

public record SignalDto(Guid Id, string EventId, string Market, string Screen, string Key, int Tier, string Title,
    string Headline, string Thesis, JsonElement Evidence, string Horizon, int? HorizonDays, string? Proposal,
    JsonElement? ProposalDetail, JsonElement Candidates, JsonElement? Context, string? Invalidation, string? Regime,
    string? NextStep, int SortOrder,
    JsonElement? Triage, string? TriageSummary, DateTime? TriagedAt, string? TriageModel,
    string Status, string? Notes, DateTime? DecidedAt, DateTime UpdatedAt);

public record SignalRunDto(Guid Id, string RunDate, string Status, bool IsTradingDay, string Summary, string? Briefing,
    JsonElement? Markets, JsonElement? Watch, List<string> Warnings, string? ReportMarkdown, string? GitSha,
    bool IsRead, string? ReadOn, DateTime PublishedAt, DateTime CreatedAt, DateTime UpdatedAt, List<SignalDto> Signals);

/// <summary>PATCH semantics: a null field keeps the stored value, an empty string clears the notes.</summary>
public record UpdateSignalRequest(string? Status, string? Notes);
public record SetSignalTriageRequest(JsonElement? Triage, string? Summary, string? Model);

/// <summary>
/// One signal as the screener publishes it. Snake_case on purpose: the same class binds the MCP tool's
/// argument and the REST body, and the screener is Python. Everything but event_id, screen and key is optional.
/// </summary>
public sealed class SignalInput
{
    public string? event_id { get; set; }
    public string? market { get; set; }
    public string? screen { get; set; }
    public string? key { get; set; }
    public int? tier { get; set; }
    public string? title { get; set; }
    public string? headline { get; set; }
    public string? thesis { get; set; }
    public JsonElement? evidence { get; set; }
    public string? horizon { get; set; }
    public int? horizon_days { get; set; }
    public string? proposal { get; set; }
    public JsonElement? proposal_detail { get; set; }
    public JsonElement? candidates { get; set; }
    public JsonElement? context { get; set; }
    public string? invalidation { get; set; }
    public string? regime { get; set; }
    public string? next_step { get; set; }
}

/// <summary>A whole run as the screener publishes it. An empty or missing signals list is a quiet day, and is stored as one.</summary>
public sealed class PublishSignalRunInput
{
    public string? run_date { get; set; }
    public string? status { get; set; }
    public bool? is_trading_day { get; set; }
    public string? summary { get; set; }
    public JsonElement? markets { get; set; }
    public JsonElement? watch { get; set; }
    public string[]? warnings { get; set; }
    public string? report_markdown { get; set; }
    public string? briefing { get; set; }
    public string? git_sha { get; set; }
    public SignalInput[]? signals { get; set; }
}
