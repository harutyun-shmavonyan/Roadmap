using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Dtos;
using Roadmap.Api.Entities;
using Roadmap.Api.Storage;

namespace Roadmap.Api.Endpoints;

public static class RoadmapEndpoints
{
    /// <summary>Flat reward for reaching a sprint goal, on top of the amounts logged toward it.</summary>
    private const double GoalBonusPoints = 10;

    public static void MapRoadmapEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/roadmaps").WithTags("Roadmaps").RequireAuthorization();

        // ===== English vocabulary (global; read-only + delete — words are added and
        // reviewed through the MCP tools, not the UI) =====
        var vocab = app.MapGroup("/api/vocab").WithTags("Vocab").RequireAuthorization();

        vocab.MapGet("/", async (RoadmapDbContext db) =>
        {
            var list = await db.VocabEntries.AsNoTracking()
                .Include(v => v.Reviews)
                .OrderByDescending(v => v.CreatedAt)
                .ToListAsync();
            return Results.Ok(list.Select(v => VocabStore.ToDto(v, includeReviews: true)));
        });

        vocab.MapGet("/stats", async (RoadmapDbContext db) => Results.Ok(await VocabStore.StatsAsync(db)));

        vocab.MapDelete("/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var v = await db.VocabEntries.FindAsync(id);
            if (v is null) return Results.NotFound();
            db.VocabEntries.Remove(v);   // reviews cascade
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ===== Daily Notes (global 'red' / 'green' books) =====
        var notes = app.MapGroup("/api/notes").WithTags("Notes").RequireAuthorization();
        notes.MapGet("/{book}", async (string book, RoadmapDbContext db) =>
        {
            var bk = book.Trim().ToLowerInvariant();
            if (bk is not ("red" or "green")) return Results.BadRequest("Invalid book. Use 'red' or 'green'.");
            var list = await db.Notes.AsNoTracking().Where(n => n.Book == bk)
                .OrderByDescending(n => n.DayNumber).ToListAsync();
            return Results.Ok(list.Select(n =>
                new NoteDto(n.Book, n.DayNumber, n.EntryDate.ToString("yyyy-MM-dd"), n.Content, n.CreatedAt, n.UpdatedAt)));
        });

        // Replace (or create) the content for one day. Keeps a single row per (book, date).
        notes.MapPut("/{book}/{dayNumber:int}", async (string book, int dayNumber, UpdateNoteRequest req, RoadmapDbContext db) =>
        {
            var bk = book.Trim().ToLowerInvariant();
            if (bk is not ("red" or "green")) return Results.BadRequest("Invalid book. Use 'red' or 'green'.");
            var note = await db.Notes.FirstOrDefaultAsync(n => n.Book == bk && n.DayNumber == dayNumber);
            if (note is null)
            {
                if (req.EntryDate is null || !DateOnly.TryParse(req.EntryDate, out var ed))
                    return Results.NotFound("No entry for that day; provide entryDate (YYYY-MM-DD) to create it.");
                note = new Note { Id = Guid.NewGuid(), Book = bk, DayNumber = dayNumber, EntryDate = ed, Content = req.Content ?? "" };
                db.Notes.Add(note);
            }
            else
            {
                note.Content = req.Content ?? "";
                note.UpdatedAt = DateTime.UtcNow;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new NoteDto(note.Book, note.DayNumber, note.EntryDate.ToString("yyyy-MM-dd"), note.Content, note.CreatedAt, note.UpdatedAt));
        });

        // ===== Articles (global Markdown reading library) =====
        var articles = app.MapGroup("/api/articles").WithTags("Articles").RequireAuthorization();

        // Reusable projection of an article's images without their (potentially large) bytes.
        static Task<List<ArticleImageDto>> LoadImageDtos(RoadmapDbContext db, Guid articleId) =>
            db.ArticleImages.AsNoTracking().Where(i => i.ArticleId == articleId)
                .OrderBy(i => i.SortOrder).ThenBy(i => i.Name)
                .Select(i => new ArticleImageDto(i.Name, i.ContentType, i.SortOrder)).ToListAsync();

        // Normalise the requested body format to a known value; anything unknown falls back to markdown.
        static string NormFormat(string? f) =>
            string.Equals(f?.Trim(), "html", StringComparison.OrdinalIgnoreCase) ? "html" : "markdown";

        // List returns summaries (no body) — the reader fetches full content per article.
        // A correlated Count subquery gives each article's image count without loading any bytes.
        articles.MapGet("/", async (RoadmapDbContext db) =>
        {
            var rows = await db.Articles.AsNoTracking()
                .OrderBy(a => a.SortOrder).ThenByDescending(a => a.CreatedAt)
                .Select(a => new { A = a, C = a.Images.Count })
                .ToListAsync();
            return Results.Ok(rows.Select(r => ArticleLogic.ToSummary(r.A, r.C)));
        });

        articles.MapGet("/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var a = await db.Articles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return a is null ? Results.NotFound() : Results.Ok(ArticleLogic.ToDetail(a, await LoadImageDtos(db, id)));
        });

        // Self-contained HTML document for an article (images inlined as data URIs). The reader
        // renders this in a sandboxed iframe and the "open in new tab" button opens it as a blob —
        // both stay behind the app's auth (this route is in the authorized group).
        articles.MapGet("/{id:guid}/html", async (Guid id, RoadmapDbContext db, IBlobStore store) =>
        {
            var a = await db.Articles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            return Results.Content(await ArticleLogic.BuildStandaloneHtmlAsync(db, store, a), "text/html; charset=utf-8");
        });

        articles.MapPost("/", async (CreateArticleRequest req, RoadmapDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Title)) return Results.BadRequest("Title is required.");
            var content = req.Content ?? "";
            var format = NormFormat(req.Format);
            var maxSort = await db.Articles.MaxAsync(a => (int?)a.SortOrder) ?? -1;
            var a = new Article
            {
                Id = Guid.NewGuid(),
                Title = req.Title.Trim(),
                Content = content,
                Format = format,
                ChatUrl = ArticleLogic.NormChatUrl(req.ChatUrl),
                ReadMinutes = req.ReadMinutes is > 0 ? req.ReadMinutes.Value : ArticleLogic.EstimateReadMinutes(content, format),
                SortOrder = maxSort + 1,
            };
            db.Articles.Add(a);
            await db.SaveChangesAsync();
            return Results.Created($"/api/articles/{a.Id}", ArticleLogic.ToDetail(a));
        });

        articles.MapPut("/{id:guid}", async (Guid id, UpdateArticleRequest req, RoadmapDbContext db) =>
        {
            var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(req.Title)) a.Title = req.Title.Trim();
            if (req.Content != null) a.Content = req.Content;
            if (req.Format != null) a.Format = NormFormat(req.Format);
            if (req.ChatUrl != null) a.ChatUrl = ArticleLogic.NormChatUrl(req.ChatUrl);
            // Explicit read time wins; otherwise re-estimate when the body changed.
            if (req.ReadMinutes is > 0) a.ReadMinutes = req.ReadMinutes.Value;
            else if (req.Content != null && (req.ReadMinutes is null)) a.ReadMinutes = ArticleLogic.EstimateReadMinutes(a.Content, a.Format);
            a.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ArticleLogic.ToDetail(a, await LoadImageDtos(db, id)));
        });

        articles.MapDelete("/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            // Legacy cleanup: articles read before reading stopped earning points still have a log.
            if (a.ReadLogId is Guid logId)
            {
                var log = await db.CustomLogs.FirstOrDefaultAsync(c => c.Id == logId);
                if (log != null) db.CustomLogs.Remove(log);
            }
            db.Articles.Remove(a);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // Mark read → records the date only. Reading no longer earns points: articles are a
        // library, not a scoring surface, so nothing is credited to a roadmap here.
        articles.MapPost("/{id:guid}/read", async (Guid id, MarkArticleReadRequest? req, RoadmapDbContext db) =>
        {
            var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            if (a.IsRead) return Results.Ok(ArticleLogic.ToDetail(a)); // idempotent

            DateOnly date = ArticleLogic.YerevanToday();
            if (!string.IsNullOrWhiteSpace(req?.Date) && !DateOnly.TryParse(req!.Date, out date))
                return Results.BadRequest("Invalid date.");

            a.IsRead = true;
            a.ReadOn = date;
            a.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ArticleLogic.ToDetail(a));
        });

        // Mark pending again. Reading no longer creates achievements, but articles read before
        // that change still carry one, so the link is still cleaned up here.
        articles.MapPost("/{id:guid}/unread", async (Guid id, RoadmapDbContext db) =>
        {
            var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            if (a.ReadLogId is Guid logId)
            {
                var log = await db.CustomLogs.FirstOrDefaultAsync(c => c.Id == logId);
                if (log != null) db.CustomLogs.Remove(log);
            }
            a.IsRead = false;
            a.ReadOn = null;
            a.ReadLogId = null;
            a.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ArticleLogic.ToDetail(a));
        });

        // Reading position — the reader posts how far down the article it is (0..1 of the scrollable
        // length) as you scroll, and jumps back to it next time the article opens, wherever it is
        // opened from. Deliberately does NOT touch UpdatedAt: a bookmark is not an edit (the reader
        // re-fetches an article's HTML whenever UpdatedAt moves, which would reload it mid-read).
        articles.MapPut("/{id:guid}/progress", async (Guid id, UpdateArticleProgressRequest req, RoadmapDbContext db) =>
        {
            var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
            if (a is null) return Results.NotFound();
            a.ReadProgress = double.IsFinite(req.Progress) ? Math.Clamp(req.Progress, 0, 1) : 0;
            // The anchor always travels with the fraction it was measured at — a stale anchor beside
            // a fresh fraction would resume somewhere the reader never was — so an absent one clears it.
            var anchor = req.Anchor?.Trim();
            a.ReadAnchor = string.IsNullOrEmpty(anchor) || anchor.Length > 64 ? null : anchor;
            a.ProgressAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ===== Article images (uploaded assets referenced from HTML bodies as {{img:NAME}}) =====

        // Upload one or more images to an article via multipart/form-data. Every file field is
        // stored keyed by its sanitized filename; re-uploading the same name replaces it. Mirrors
        // the CV upload so large binaries stream from disk instead of riding a JSON payload.
        articles.MapPost("/{id:guid}/images", async (Guid id, HttpRequest request, RoadmapDbContext db, IBlobStore store) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest("Expected multipart/form-data with one or more file fields.");
            var article = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
            if (article is null) return Results.NotFound();
            var form = await request.ReadFormAsync();
            if (form.Files.Count == 0) return Results.BadRequest("No files uploaded.");

            var saved = new List<object>();
            foreach (var file in form.Files)
            {
                if (file.Length == 0) continue;
                if (file.Length > 40 * 1024 * 1024) return Results.BadRequest($"Image '{file.FileName}' exceeds 40 MB.");
                var name = ArticleLogic.SanitizeImageName(file.FileName);
                if (string.IsNullOrEmpty(name)) return Results.BadRequest("An uploaded image is missing a usable filename.");
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                var bytes = ms.ToArray();
                var ct = string.IsNullOrWhiteSpace(file.ContentType) || file.ContentType == "application/octet-stream"
                    ? ArticleLogic.GuessContentType(name) : file.ContentType;

                await ArticleLogic.StoreImageAsync(db, store, id, name, ct, bytes);
                saved.Add(new { name, contentType = ct, bytes = bytes.Length, reference = $"{{{{img:{name}}}}}" });
            }
            article.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { articleId = id, images = saved });
        }).DisableAntiforgery();

        // Raw bytes for one image — used by the editor's image manager to preview thumbnails.
        articles.MapGet("/{id:guid}/images/{name}", async (Guid id, string name, RoadmapDbContext db, IBlobStore store) =>
        {
            var img = await db.ArticleImages.AsNoTracking().Where(i => i.ArticleId == id && i.Name == name)
                .Select(i => new { i.ContentType, i.StorageKey, Inline = i.StorageKey == null ? i.Data : null })
                .FirstOrDefaultAsync();
            var bytes = img is null ? null : await BlobFiles.LoadAsync(store, img.StorageKey, img.Inline);
            return bytes is null ? Results.NotFound() : Results.File(bytes, img!.ContentType);
        });

        articles.MapDelete("/{id:guid}/images/{name}", async (Guid id, string name, RoadmapDbContext db) =>
        {
            var img = await db.ArticleImages.FirstOrDefaultAsync(i => i.ArticleId == id && i.Name == name);
            if (img is null) return Results.NotFound();
            db.ArticleImages.Remove(img);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ===== Professional Newsletter (agent-published HTML editions; a rolling 14-day window) =====
        var newsletters = app.MapGroup("/api/newsletters").WithTags("Newsletter").RequireAuthorization();

        // List without the HTML — the editions are large, and the list only needs their headings.
        newsletters.MapGet("/", async (RoadmapDbContext db) =>
        {
            var rows = await db.NewsletterIssues.AsNoTracking()
                .OrderByDescending(n => n.IssueDate).ToListAsync();
            return Results.Ok(rows.Select(NewsletterLogic.ToSummary));
        });

        // Where the next run should pick up. The agent asks this before it scans anything.
        newsletters.MapGet("/cursor", async (RoadmapDbContext db) =>
        {
            var all = await db.NewsletterIssues.AsNoTracking().ToListAsync();
            return Results.Ok(NewsletterLogic.BuildCursor(all, DateTime.UtcNow));
        });

        // The edition itself. Served as a document (not JSON) so the reader can hand it straight
        // to an iframe or a new tab; it stays behind auth like everything in this group.
        newsletters.MapGet("/{id:guid}/html", async (Guid id, RoadmapDbContext db) =>
        {
            var n = await db.NewsletterIssues.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return n is null ? Results.NotFound() : Results.Content(n.Html, "text/html; charset=utf-8");
        });

        newsletters.MapPost("/", async (PublishNewsletterRequest req, RoadmapDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Html)) return Results.BadRequest("Html is required.");
            var issueDate = ArticleLogic.YerevanToday();
            if (!string.IsNullOrWhiteSpace(req.IssueDate) && !DateOnly.TryParse(req.IssueDate, out issueDate))
                return Results.BadRequest("Invalid issueDate.");
            DateOnly? coveredFrom = null;
            if (!string.IsNullOrWhiteSpace(req.CoveredFrom))
            {
                if (!DateOnly.TryParse(req.CoveredFrom, out var cf)) return Results.BadRequest("Invalid coveredFrom.");
                coveredFrom = cf;
            }
            var (issue, replaced, pruned) = await NewsletterLogic.PublishAsync(
                db, req.Html!, issueDate, req.Title, coveredFrom, req.CoveredUntil, req.ItemCount);
            return Results.Ok(new { issue = NewsletterLogic.ToSummary(issue), replaced, pruned });
        });

        newsletters.MapPost("/{id:guid}/read", async (Guid id, RoadmapDbContext db) =>
        {
            var n = await db.NewsletterIssues.FirstOrDefaultAsync(x => x.Id == id);
            if (n is null) return Results.NotFound();
            n.IsRead = true;
            n.ReadOn = ArticleLogic.YerevanToday();
            n.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(NewsletterLogic.ToSummary(n));
        });

        newsletters.MapPost("/{id:guid}/unread", async (Guid id, RoadmapDbContext db) =>
        {
            var n = await db.NewsletterIssues.FirstOrDefaultAsync(x => x.Id == id);
            if (n is null) return Results.NotFound();
            n.IsRead = false;
            n.ReadOn = null;
            n.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(NewsletterLogic.ToSummary(n));
        });

        // The reader's ratings of stories — the newsletter agent's calibration set (NewsletterRatingLogic).
        newsletters.MapGet("/ratings", async (string? category, RoadmapDbContext db) =>
            Results.Ok(await NewsletterRatingLogic.ListAsync(db, category)));

        newsletters.MapPut("/ratings", async (RateNewsletterStoryRequest req, RoadmapDbContext db) =>
        {
            var (error, rating, _) = await NewsletterRatingLogic.UpsertAsync(db, req);
            return error is not null ? Results.BadRequest(error) : Results.Ok(rating);
        });

        newsletters.MapDelete("/ratings", async (string? url, RoadmapDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(url)) return Results.BadRequest("url is required.");
            return await NewsletterRatingLogic.DeleteAsync(db, url) ? Results.NoContent() : Results.NotFound();
        });

        // ===== Nutrition (global — the meal book behind the Nutrition tab) =====
        // Full CRUD: unlike vocab/jobs these are written straight from the UI.
        var meals = app.MapGroup("/api/meals").WithTags("Meals").RequireAuthorization();

        // ?slot=breakfast filters to one part of the day; omit it for the whole book.
        meals.MapGet("/", async (string? slot, RoadmapDbContext db) =>
        {
            MealSlot? filter = null;
            if (!string.IsNullOrWhiteSpace(slot))
            {
                if (!Enum.TryParse<MealSlot>(slot, true, out var parsed)) return Results.BadRequest($"Unknown slot '{slot}'.");
                filter = parsed;
            }
            var q = db.Meals.AsNoTracking();
            if (filter is not null) q = q.Where(m => m.Slot == filter);
            // Ordered by protein per calorie, densest first — see MealLogic.InBookOrder.
            var list = MealLogic.InBookOrder(await q.ToListAsync());
            // One metadata query for the whole book — the photo bytes never ride along with a list.
            var images = await MealLogic.ImageMetaMapAsync(db);
            return Results.Ok(list.Select(m => MealLogic.ToDto(m, images.Lookup(m.Id))));
        });

        meals.MapPost("/", async (SaveMealRequest req, RoadmapDbContext db) =>
        {
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest("Name is required.");
            if (!TryParseSlot(req.Slot, out var slotValue)) return Results.BadRequest($"Unknown slot '{req.Slot}'.");

            // SortOrder is only the tiebreak between meals of equal protein density; a new meal
            // takes the last position so equal-density meals keep a stable order.
            var maxOrder = await db.Meals.Where(m => m.Slot == slotValue)
                .Select(m => (int?)m.SortOrder).MaxAsync() ?? -1;

            var meal = new Meal { Id = Guid.NewGuid(), Slot = slotValue, SortOrder = maxOrder + 1 };
            ApplyMeal(meal, req, name);
            db.Meals.Add(meal);
            await db.SaveChangesAsync();
            return Results.Ok(ToMealDto(meal)); // brand new — it cannot have a photo yet
        });

        // Whole-meal replace: lists left out of the body are cleared, not kept.
        meals.MapPut("/{id:guid}", async (Guid id, SaveMealRequest req, RoadmapDbContext db) =>
        {
            var meal = await db.Meals.FindAsync(id);
            if (meal is null) return Results.NotFound();
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest("Name is required.");
            if (!TryParseSlot(req.Slot, out var slotValue)) return Results.BadRequest($"Unknown slot '{req.Slot}'.");

            // Moving a meal to another slot gives it the last tiebreak position there.
            if (slotValue != meal.Slot)
            {
                meal.SortOrder = (await db.Meals.Where(m => m.Slot == slotValue)
                    .Select(m => (int?)m.SortOrder).MaxAsync() ?? -1) + 1;
                meal.Slot = slotValue;
            }
            ApplyMeal(meal, req, name);
            meal.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ToMealDto(meal, await MealLogic.ImageMetaAsync(db, id)));
        });

        meals.MapPatch("/{id:guid}/favorite", async (Guid id, RoadmapDbContext db) =>
        {
            var meal = await db.Meals.FindAsync(id);
            if (meal is null) return Results.NotFound();
            meal.IsFavorite = !meal.IsFavorite;
            meal.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ToMealDto(meal, await MealLogic.ImageMetaAsync(db, id)));
        });

        meals.MapDelete("/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var meal = await db.Meals.FindAsync(id);
            if (meal is null) return Results.NotFound();
            // The photo row cascades with the meal.
            db.Meals.Remove(meal);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ===== The meal photo (optional, one per meal) =====

        // Upload or replace it via multipart/form-data with a single file field. Mirrors the
        // article image upload so a phone-sized photo streams instead of riding a JSON payload.
        meals.MapPost("/{id:guid}/image", async (Guid id, HttpRequest request, RoadmapDbContext db, IBlobStore store) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest("Expected multipart/form-data with one file field.");
            var meal = await db.Meals.FindAsync(id);
            if (meal is null) return Results.NotFound();

            var form = await request.ReadFormAsync();
            var file = form.Files.FirstOrDefault(f => f.Length > 0);
            if (file is null) return Results.BadRequest("No image uploaded.");
            if (file.Length > MealLogic.MaxImageBytes) return Results.BadRequest($"Image exceeds {MealLogic.MaxImageHelp}.");

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var bytes = ms.ToArray();

            var ct = MealLogic.ResolveImageContentType(file.ContentType, file.FileName, bytes);
            if (ct is null) return Results.BadRequest("Only image files are accepted (png, jpeg, gif, webp, avif).");

            var image = await MealLogic.StoreImageAsync(db, store, meal, bytes, ct, file.FileName);
            await db.SaveChangesAsync();
            return Results.Ok(MealLogic.ToDto(meal, new MealLogic.ImageMeta(image.ContentType, image.UpdatedAt)));
        }).DisableAntiforgery();

        // Raw bytes for the tab to render. Fetched with the same bearer token as everything else,
        // so the client turns it into an object URL rather than pointing an <img> straight here.
        meals.MapGet("/{id:guid}/image", async (Guid id, RoadmapDbContext db, IBlobStore store) =>
        {
            var img = await db.MealImages.AsNoTracking().Where(i => i.MealId == id)
                .Select(i => new { i.ContentType, i.StorageKey, Inline = i.StorageKey == null ? i.Data : null })
                .FirstOrDefaultAsync();
            var bytes = img is null ? null : await BlobFiles.LoadAsync(store, img.StorageKey, img.Inline);
            return bytes is null ? Results.NotFound() : Results.File(bytes, img!.ContentType);
        });

        meals.MapDelete("/{id:guid}/image", async (Guid id, RoadmapDbContext db) =>
        {
            var img = await db.MealImages.FirstOrDefaultAsync(i => i.MealId == id);
            if (img is null) return Results.NotFound();
            db.MealImages.Remove(img);
            var meal = await db.Meals.FindAsync(id);
            if (meal is not null) meal.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ===== Roadmaps =====
        group.MapGet("/", async (RoadmapDbContext db) =>
            Results.Ok(await db.Roadmaps.OrderBy(r => r.CreatedAt)
                .Select(r => new RoadmapSummaryDto(r.Id, r.Name, r.Description, r.CreatedAt)).ToListAsync()));

        group.MapGet("/{roadmapId:guid}/tree", async (Guid roadmapId, RoadmapDbContext db) =>
        {
            var rm = await db.Roadmaps.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roadmapId);
            if (rm is null) return Results.NotFound();
            var nodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId).OrderBy(n => n.SortOrder).ToListAsync();
            var links = await db.NodeCategoryLinks.AsNoTracking().Where(l => nodes.Select(n => n.Id).Contains(l.NodeId)).ToListAsync();
            var lk = nodes.ToDictionary(n => n.Id);
            return Results.Ok(new RoadmapTreeDto(rm.Id, rm.Name, rm.Description, BuildTree(nodes, links, lk, null)));
        });

        group.MapGet("/{roadmapId:guid}/actionables", async (Guid roadmapId, string? status, RoadmapDbContext db) =>
        {
            var nodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId).OrderBy(n => n.SortOrder).ToListAsync();
            var acts = nodes.Where(n => n.IsActionable).AsEnumerable();
            if (!string.IsNullOrEmpty(status) && Enum.TryParse<ActionItemStatus>(status, true, out var ps)) acts = acts.Where(n => n.Status == ps);
            var lk = nodes.ToDictionary(n => n.Id);
            var ids = acts.Select(n => n.Id).ToList();
            var logs = await db.WorkLogs.Where(w => w.RoadmapId == roadmapId && ids.Contains(w.NodeId))
                .GroupBy(w => w.NodeId).Select(g => new { g.Key, Total = g.Sum(w => w.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Total);
            return Results.Ok(acts.Select(n => new ActionableItemDto(n.Id, n.Title, BuildPath(n, lk), n.Status.ToString(),
                n.Unit, n.TotalSize, n.UnitsPerHour, n.PointsPerUnit, logs.GetValueOrDefault(n.Id, 0), n.ScheduleTemplate)).ToList());
        });

        // ===== Schedule (daily view) =====
        group.MapGet("/{roadmapId:guid}/schedule/{date}", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var sprint = await db.Sprints.AsNoTracking().Where(s => s.RoadmapId == roadmapId && s.StartDate <= pd && s.EndDate >= pd).FirstOrDefaultAsync();
            var sprintDto = sprint is null ? null : ToSprintDto(sprint);
            if (sprint is null)
                return Results.Ok(new { blocks = new List<ScheduleBlockDto>(), activeSprint = (SprintDto?)null });

            var dow = (int)pd.DayOfWeek;
            var relaxSet = ParseRelaxDays(sprint.RelaxDays);
            var isRelaxDay = relaxSet.Contains(pd.ToString("yyyy-MM-dd"));
            var allNodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId).OrderBy(n => n.SortOrder).ToListAsync();
            var schedBlocks = await db.ScheduleBlocks.AsNoTracking().Include(sb => sb.Items).Where(sb => sb.RoadmapId == roadmapId).ToListAsync();
            var lk = allNodes.ToDictionary(n => n.Id);
            var logTotals = await db.WorkLogs.AsNoTracking().Where(w => w.RoadmapId == roadmapId)
                .GroupBy(w => w.NodeId).Select(g => new { g.Key, Total = g.Sum(w => w.Amount) })
                .ToDictionaryAsync(x => x.Key, x => x.Total);
            var workLogDatesList = await db.WorkLogs.AsNoTracking()
                .Where(w => w.RoadmapId == roadmapId)
                .Select(w => new { w.NodeId, w.Date })
                .ToListAsync();
            var workLogDates = workLogDatesList
                .GroupBy(w => w.NodeId)
                .ToDictionary(g => g.Key, g => new HashSet<DateOnly>(g.Select(w => w.Date)));
            // Date each node was completed — used so that completing a task only advances the
            // queue from the NEXT day onward, leaving the completion day and earlier untouched.
            var completionRaw = await db.StatusChanges.AsNoTracking()
                .Where(s => s.RoadmapId == roadmapId && s.NewStatus == ActionItemStatus.Completed)
                .Select(s => new { s.NodeId, s.ChangedAt })
                .ToListAsync();
            var completionDates = completionRaw
                .GroupBy(s => s.NodeId)
                .ToDictionary(g => g.Key, g => AppClock.ToLocalDate(g.Max(x => x.ChangedAt)));
            var today = AppClock.Today();

            var blocks = new List<ScheduleBlockDto>();
            var scheduledNodeIds = new HashSet<Guid>();

            if (!isRelaxDay)
            {
                ScheduleBlockDto MakeBlock(RoadmapNode item, TemplateData eff, int dayOfWeek)
                {
                    var dur = eff.GetDurationMinutes(dayOfWeek);
                    var start = eff.GetStartMinute(dayOfWeek);
                    var planned = item.UnitsPerHour.HasValue ? (dur / 60.0) * item.UnitsPerHour.Value : 0;
                    var logged = logTotals.GetValueOrDefault(item.Id, 0);
                    var totalSize = item.TotalSize ?? 0;
                    var pct = totalSize > 0 ? Math.Round(logged / totalSize * 100, 1) : 0;
                    return new ScheduleBlockDto(item.Id, item.Title, BuildPath(item, lk), item.Unit,
                        item.UnitsPerHour, planned, start, dur, logged, item.TotalSize, pct, item.PointsPerUnit, item.IsChecklist);
                }

                // Schedule block queues
                foreach (var sblock in schedBlocks)
                {
                    var blockTmpl = ParseTemplate(sblock.ScheduleTemplate);
                    if (blockTmpl is null || !blockTmpl.Days.Contains(dow)) continue;

                    if (sblock.Mode == ScheduleBlockMode.Pool)
                    {
                        // A pool block puts *itself* on the calendar, measured in hours — its
                        // items don't share a unit. Which item you actually work is decided at
                        // log time, from the picker carried on the row, in that item's own unit.
                        var pool = BuildPool(sblock, logTotals);
                        if (pool is null || pool.RemainingHours <= 0.01) continue;

                        var poolDur = blockTmpl.GetDurationMinutes(dow);
                        var poolHours = Math.Min(poolDur / 60.0, pool.RemainingHours);
                        // Everything logged so far, converted to hours at each item's own rate —
                        // the only way pages and episodes add up to one figure.
                        var poolLoggedHours = pool.Items.Sum(n => UnitsToHours(n, logTotals.GetValueOrDefault(n.Id, 0)));
                        // Only a pool where every item is sized has a total worth showing.
                        double? poolSizeHours = pool.Items.All(n => n.TotalSize.HasValue && n.UnitsPerHour is > 0)
                            ? pool.Items.Sum(n => UnitsToHours(n, n.TotalSize!.Value))
                            : null;
                        var poolPct = poolSizeHours is > 0 ? Math.Round(poolLoggedHours / poolSizeHours.Value * 100, 1) : 0;

                        blocks.Add(new ScheduleBlockDto(null, sblock.Name, sblock.Name, PoolUnit,
                            1, Math.Round(poolHours, 3),
                            blockTmpl.GetStartMinute(dow), poolDur,
                            Math.Round(poolLoggedHours, 2),
                            poolSizeHours.HasValue ? Math.Round(poolSizeHours.Value, 1) : null, poolPct,
                            Math.Round(pool.AvgPointsPerHour, 3), false, sblock.Id,
                            pool.Items.Select(n => new ScheduleBlockOptionDto(n.Id, n.Title, BuildPath(n, lk),
                                n.Unit, n.TotalSize, logTotals.GetValueOrDefault(n.Id, 0), n.UnitsPerHour,
                                n.PointsPerUnit, n.IsChecklist)).ToList()));
                        continue;
                    }

                    // Completed items stay in the queue so past/current days keep showing them;
                    // the projection advances past them only after their completion date.
                    var queue = sblock.Items
                        .Where(n => n.IsActionable && (n.Status == ActionItemStatus.Active || n.Status == ActionItemStatus.NotStarted || n.Status == ActionItemStatus.Completed))
                        .OrderBy(n => n.BlockSortOrder).ToList();
                    if (queue.Count == 0) continue;
                    var projected = ProjectBlockQueueToDate(queue, blockTmpl, pd, sprint.StartDate, workLogDates, completionDates, today);
                    if (projected is null) continue;
                    blocks.Add(MakeBlock(projected, blockTmpl, dow));
                    scheduledNodeIds.Add(projected.Id);
                }

                // Self-scheduled items
                var blockItemIds = new HashSet<Guid>(schedBlocks.SelectMany(sb => sb.Items.Select(i => i.Id)));
                foreach (var n in allNodes.Where(n => n.IsActionable && n.ScheduleTemplate != null
                    && (n.Status == ActionItemStatus.Active || n.Status == ActionItemStatus.NotStarted)
                    && !scheduledNodeIds.Contains(n.Id) && !blockItemIds.Contains(n.Id)))
                {
                    var tmpl = ParseTemplate(n.ScheduleTemplate);
                    if (tmpl is null || !tmpl.Days.Contains(dow)) continue;
                    blocks.Add(MakeBlock(n, tmpl, dow));
                }
            }

            // Weighted sprints: stamp each card with today's coefficient (overdone items give,
            // underdone ones receive) and what a unit is worth at it, and compute the day's
            // earned points server-side — the client can't settle the day's bank itself. Fixed sprints leave all of it null and the client behaves as before.
            double? dayEarnedPoints = null;
            // Every committed item's coefficient today, scheduled today or not, so work logged
            // on an item from outside its card (the custom-achievement picker) can be previewed
            // at the price it will actually get. Pool members are priced by their block, per
            // unit of their own. Items missing here are bonus work, always nominal.
            Dictionary<Guid, ItemPriceDto>? itemPrices = null;
            var schedPricing = await ComputeWeightedPricingAsync(db, sprint);
            if (schedPricing is not null)
            {
                itemPrices = [];
                foreach (var key in schedPricing.NominalPpu.Keys)
                    if (schedPricing.PricePercentFor(key, pd) is double pct && !schedPricing.PoolOfNode.ContainsValue(key))
                        itemPrices[key] = new ItemPriceDto(pct, Math.Round(schedPricing.TargetPriceFor(key, pd, 0), 3));
                foreach (var (nodeId, blockId) in schedPricing.PoolOfNode)
                    if (schedPricing.PricePercentFor(blockId, pd) is double pct
                        && schedPricing.MemberUnitsPerHour.GetValueOrDefault(nodeId) is double uph && uph > 0)
                        itemPrices[nodeId] = new ItemPriceDto(pct, Math.Round(schedPricing.TargetPriceFor(blockId, pd, 0) / uph, 3));

                blocks = blocks.Select(b =>
                {
                    if ((b.NodeId ?? b.BlockId) is not Guid key) return b;
                    return b with
                    {
                        EffectivePointsPerUnit = Math.Round(schedPricing.TargetPriceFor(key, pd, b.PointsPerUnit ?? 0), 3),
                        PricePercent = schedPricing.PricePercentFor(key, pd)
                    };
                }).ToList();

                var dayLogs = await db.WorkLogs.AsNoTracking()
                    .Where(w => w.RoadmapId == roadmapId && w.Date == pd).ToListAsync();
                dayEarnedPoints = Math.Round(dayLogs.Sum(w =>
                    schedPricing.LogPoints(w.NodeId, pd, w.Amount,
                        lk.TryGetValue(w.NodeId, out var n) ? n.PointsPerUnit ?? 0 : 0)), 1);
            }

            return Results.Ok(new { blocks, activeSprint = sprintDto, isRelaxDay, dayEarnedPoints, itemPrices });
        });

        group.MapPost("/", async (CreateRoadmapRequest req, RoadmapDbContext db) =>
        {
            var rm = new RoadmapDefinition { Id = Guid.NewGuid(), Name = req.Name, Description = req.Description };
            db.Roadmaps.Add(rm); await db.SaveChangesAsync();
            return Results.Created("", new RoadmapSummaryDto(rm.Id, rm.Name, rm.Description, rm.CreatedAt));
        });

        group.MapDelete("/{roadmapId:guid}", async (Guid roadmapId, RoadmapDbContext db) =>
        {
            var rm = await db.Roadmaps.FindAsync(roadmapId); if (rm is null) return Results.NotFound();
            db.Roadmaps.Remove(rm); await db.SaveChangesAsync(); return Results.NoContent();
        });

        group.MapGet("/{roadmapId:guid}/history", async (Guid roadmapId, int? limit, RoadmapDbContext db) =>
        {
            var q = db.StatusChanges.AsNoTracking().Include(s => s.Node).Where(s => s.RoadmapId == roadmapId).OrderByDescending(s => s.ChangedAt);
            var changes = await (limit.HasValue ? q.Take(limit.Value) : q.Take(100)).ToListAsync();
            return Results.Ok(changes.Select(s => new StatusChangeDto(s.Id, s.NodeId, s.Node.Title, s.OldStatus.ToString(), s.NewStatus.ToString(), s.Trigger, s.ChangedAt.ToString("yyyy-MM-dd HH:mm:ss"))));
        });

        // ===== Nodes =====
        var nodes = app.MapGroup("/api/roadmaps/{roadmapId:guid}/nodes").WithTags("Nodes");

        nodes.MapPost("/", async (Guid roadmapId, CreateNodeRequest req, RoadmapDbContext db) =>
        {
            if (!await db.Roadmaps.AnyAsync(r => r.Id == roadmapId)) return Results.NotFound();
            if (req.ParentId.HasValue && !await db.Nodes.AnyAsync(n => n.Id == req.ParentId.Value && n.RoadmapId == roadmapId)) return Results.NotFound();
            var node = new RoadmapNode { Id = Guid.NewGuid(), RoadmapId = roadmapId, ParentId = req.ParentId,
                Title = req.Title, IsActionable = req.IsActionable, SortOrder = req.SortOrder,
                Unit = req.Unit, TotalSize = req.TotalSize, UnitsPerHour = req.UnitsPerHour,
                PointsPerUnit = req.PointsPerUnit, ScheduleTemplate = req.ScheduleTemplate,
                IsChecklist = req.IsChecklist };
            db.Nodes.Add(node); await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.Created("", new NodeDto(node.Id, node.ParentId, node.Title, node.IsActionable, node.Status.ToString(),
                node.Unit, node.TotalSize, node.UnitsPerHour, node.PointsPerUnit, node.ScheduleTemplate, node.SortOrder, node.ScheduleBlockId, node.BlockSortOrder, [], [], node.IsChecklist));
        });

        nodes.MapPut("/{nodeId:guid}", async (Guid roadmapId, Guid nodeId, UpdateNodeRequest req, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound();
            node.Title = req.Title; node.IsActionable = req.IsActionable; node.SortOrder = req.SortOrder;
            node.IsChecklist = req.IsChecklist;
            node.Unit = req.Unit; node.TotalSize = req.TotalSize; node.UnitsPerHour = req.UnitsPerHour;
            node.PointsPerUnit = req.PointsPerUnit; node.ScheduleTemplate = req.ScheduleTemplate;
            await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        nodes.MapPatch("/{nodeId:guid}/status", async (Guid roadmapId, Guid nodeId, UpdateNodeStatusRequest req, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound();
            if (!Enum.TryParse<ActionItemStatus>(req.Status, true, out var st)) return Results.BadRequest("Invalid status");
            var old = node.Status; if (old == st) return Results.NoContent();
            node.Status = st;
            db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = roadmapId, NodeId = nodeId, OldStatus = old, NewStatus = st, Trigger = "manual" });
            if (st == ActionItemStatus.Completed)
                await ActivateNextInQueue(db, node);
            await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        nodes.MapPatch("/{nodeId:guid}/move", async (Guid roadmapId, Guid nodeId, MoveNodeRequest req, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound();
            if (req.NewParentId.HasValue) { var d = await GetDescendantIds(db, roadmapId, nodeId); if (d.Contains(req.NewParentId.Value)) return Results.BadRequest("Cycle"); }
            node.ParentId = req.NewParentId; node.SortOrder = req.SortOrder; await db.SaveChangesAsync(); return Results.NoContent();
        });

        nodes.MapPatch("/{nodeId:guid}/reorder", async (Guid roadmapId, Guid nodeId, ReorderNodeRequest req, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound();
            var siblings = await db.Nodes.Where(n => n.RoadmapId == roadmapId && n.ParentId == node.ParentId)
                .OrderBy(n => n.SortOrder).ThenBy(n => n.CreatedAt).ToListAsync();
            var idx = siblings.FindIndex(n => n.Id == nodeId);
            if (idx < 0) return Results.NotFound();
            var targetIdx = req.Direction == "up" ? idx - 1 : idx + 1;
            if (targetIdx < 0 || targetIdx >= siblings.Count) return Results.BadRequest("Already at the edge.");
            var other = siblings[targetIdx];
            (node.SortOrder, other.SortOrder) = (other.SortOrder, node.SortOrder);
            if (node.SortOrder == other.SortOrder) { if (req.Direction == "up") node.SortOrder--; else node.SortOrder++; }
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        nodes.MapPost("/{nodeId:guid}/categories", async (Guid roadmapId, Guid nodeId, AddCategoryLinkRequest req, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound(); if (!node.IsActionable) return Results.BadRequest("Not actionable");
            var cat = await db.Nodes.FirstOrDefaultAsync(n => n.Id == req.CategoryId && n.RoadmapId == roadmapId && !n.IsActionable);
            if (cat is null) return Results.NotFound();
            if (await db.NodeCategoryLinks.AnyAsync(l => l.NodeId == nodeId && l.CategoryId == req.CategoryId)) return Results.Conflict("Exists");
            var link = new NodeCategoryLink { Id = Guid.NewGuid(), NodeId = nodeId, CategoryId = req.CategoryId };
            db.NodeCategoryLinks.Add(link); await db.SaveChangesAsync();
            return Results.Created("", new CategoryLinkDto(link.Id, cat.Id, cat.Title));
        });

        nodes.MapDelete("/{nodeId:guid}/categories/{linkId:guid}", async (Guid roadmapId, Guid nodeId, Guid linkId, RoadmapDbContext db) =>
        {
            var link = await db.NodeCategoryLinks.FirstOrDefaultAsync(l => l.Id == linkId && l.NodeId == nodeId);
            if (link is null) return Results.NotFound(); db.NodeCategoryLinks.Remove(link); await db.SaveChangesAsync(); return Results.NoContent();
        });

        nodes.MapDelete("/{nodeId:guid}", async (Guid roadmapId, Guid nodeId, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound(); db.Nodes.Remove(node); await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        // Node subpoint templates (used by checklist nodes)
        nodes.MapGet("/{nodeId:guid}/subpoints", async (Guid roadmapId, Guid nodeId, RoadmapDbContext db) =>
        {
            if (!await db.Nodes.AnyAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId)) return Results.NotFound();
            var sps = await db.NodeSubPoints.AsNoTracking().Where(s => s.NodeId == nodeId).OrderBy(s => s.SortOrder).ToListAsync();
            return Results.Ok(sps.Select(s => new NodeSubPointDto(s.Id, s.Title, s.SortOrder)));
        });

        nodes.MapPost("/{nodeId:guid}/subpoints", async (Guid roadmapId, Guid nodeId, CreateNodeSubPointRequest req, RoadmapDbContext db) =>
        {
            if (!await db.Nodes.AnyAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId)) return Results.NotFound();
            var maxSort = await db.NodeSubPoints.Where(s => s.NodeId == nodeId).MaxAsync(s => (int?)s.SortOrder) ?? -1;
            var sp = new NodeSubPoint { Id = Guid.NewGuid(), NodeId = nodeId, Title = req.Title.Trim(), SortOrder = maxSort + 1 };
            db.NodeSubPoints.Add(sp); await db.SaveChangesAsync();
            return Results.Created("", new NodeSubPointDto(sp.Id, sp.Title, sp.SortOrder));
        });

        nodes.MapPatch("/{nodeId:guid}/subpoints/{spId:guid}", async (Guid roadmapId, Guid nodeId, Guid spId, UpdateNodeSubPointRequest req, RoadmapDbContext db) =>
        {
            var sp = await db.NodeSubPoints.FirstOrDefaultAsync(s => s.Id == spId && s.NodeId == nodeId);
            if (sp is null) return Results.NotFound();
            if (!await db.Nodes.AnyAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId)) return Results.NotFound();
            sp.Title = req.Title.Trim(); await db.SaveChangesAsync(); return Results.NoContent();
        });

        nodes.MapDelete("/{nodeId:guid}/subpoints/{spId:guid}", async (Guid roadmapId, Guid nodeId, Guid spId, RoadmapDbContext db) =>
        {
            var sp = await db.NodeSubPoints.FirstOrDefaultAsync(s => s.Id == spId && s.NodeId == nodeId);
            if (sp is null) return Results.NotFound();
            if (!await db.Nodes.AnyAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId)) return Results.NotFound();
            db.NodeSubPoints.Remove(sp); await db.SaveChangesAsync(); return Results.NoContent();
        });

        nodes.MapGet("/{nodeId:guid}/history", async (Guid roadmapId, Guid nodeId, RoadmapDbContext db) =>
        {
            var changes = await db.StatusChanges.AsNoTracking().Include(s => s.Node)
                .Where(s => s.RoadmapId == roadmapId && s.NodeId == nodeId).OrderByDescending(s => s.ChangedAt).ToListAsync();
            return Results.Ok(changes.Select(s => new StatusChangeDto(s.Id, s.NodeId, s.Node.Title, s.OldStatus.ToString(), s.NewStatus.ToString(), s.Trigger, s.ChangedAt.ToString("yyyy-MM-dd HH:mm:ss"))));
        });

        // Work log history for a specific node (all-time, across sprints)
        nodes.MapGet("/{nodeId:guid}/logs", async (Guid roadmapId, Guid nodeId, RoadmapDbContext db) =>
        {
            var node = await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound();
            var logs = await db.WorkLogs.AsNoTracking().Include(w => w.Sprint)
                .Where(w => w.NodeId == nodeId && w.RoadmapId == roadmapId)
                .OrderByDescending(w => w.Date).ToListAsync();
            return Results.Ok(new WorkLogHistoryDto(node.Id, node.Title, node.Unit,
                logs.Select(w => new WorkLogHistoryEntryDto(w.Id, w.Date.ToString("yyyy-MM-dd"), w.Amount, w.Note, w.Sprint.Name)).ToList()));
        });

        // ===== Sprints =====
        var sprints = app.MapGroup("/api/roadmaps/{roadmapId:guid}/sprints").WithTags("Sprints");

        sprints.MapGet("/", async (Guid roadmapId, RoadmapDbContext db) =>
            Results.Ok((await db.Sprints.AsNoTracking().Where(s => s.RoadmapId == roadmapId).OrderByDescending(s => s.StartDate)
                .ToListAsync()).Select(ToSprintDto).ToList()));

        sprints.MapPost("/", async (Guid roadmapId, CreateSprintRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(req.StartDate, out var s) || !DateOnly.TryParse(req.EndDate, out var e)) return Results.BadRequest("Bad dates");
            if (e <= s) return Results.BadRequest("End must be after start");
            var overlap = await db.Sprints.AnyAsync(x => x.RoadmapId == roadmapId && x.StartDate <= e && x.EndDate >= s);
            if (overlap) return Results.BadRequest("Sprint dates overlap with an existing sprint.");
            var mode = ScoringMode.Fixed;
            if (!string.IsNullOrWhiteSpace(req.ScoringMode) && !Enum.TryParse(req.ScoringMode, ignoreCase: true, out mode))
                return Results.BadRequest("ScoringMode must be 'Fixed' or 'Weighted'.");
            var sp = new Sprint { Id = Guid.NewGuid(), RoadmapId = roadmapId, Name = req.Name, StartDate = s, EndDate = e, ScoringMode = mode };
            db.Sprints.Add(sp); await db.SaveChangesAsync();
            return Results.Created("", ToSprintDto(sp));
        });

        sprints.MapDelete("/{sprintId:guid}", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sp = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sp is null) return Results.NotFound(); db.Sprints.Remove(sp); await db.SaveChangesAsync(); return Results.NoContent();
        });

        sprints.MapPatch("/{sprintId:guid}/close", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sp = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sp is null) return Results.NotFound();
            if (!sp.IsOpen) return Results.BadRequest("Already closed.");
            var yesterday = AppClock.Today().AddDays(-1);
            sp.EndDate = sp.StartDate > AppClock.Today() ? sp.StartDate.AddDays(-1) : yesterday;
            await db.SaveChangesAsync();
            return Results.Ok(ToSprintDto(sp));
        });

        // Edit sprint name/dates. Safe after start: past plan rows are frozen history, and
        // Performance is window-filtered to [StartDate, EndDate], so changing the end date
        // (e.g. to complete early) reshapes the performance numbers without touching data.
        // Extending the end date re-plans the added days from today's state.
        sprints.MapPatch("/{sprintId:guid}", async (Guid roadmapId, Guid sprintId, UpdateSprintRequest req, RoadmapDbContext db) =>
        {
            var sp = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sp is null) return Results.NotFound();
            if (!DateOnly.TryParse(req.StartDate, out var s) || !DateOnly.TryParse(req.EndDate, out var e))
                return Results.BadRequest("Invalid date.");
            if (e < s) return Results.BadRequest("End date must be on or after start date.");
            var overlap = await db.Sprints.AnyAsync(x => x.RoadmapId == roadmapId && x.Id != sprintId && x.StartDate <= e && x.EndDate >= s);
            if (overlap) return Results.BadRequest("Sprint dates overlap with an existing sprint.");
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest("Name is required.");
            sp.Name = req.Name.Trim();
            sp.StartDate = s;
            sp.EndDate = e;
            await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.Ok(ToSprintDto(sp));
        });

        sprints.MapPatch("/{sprintId:guid}/relax/{date}", async (Guid roadmapId, Guid sprintId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var sp = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sp is null) return Results.NotFound();
            var days = ParseRelaxDays(sp.RelaxDays);
            var ds = pd.ToString("yyyy-MM-dd");
            if (days.Contains(ds)) days.Remove(ds); else days.Add(ds);
            sp.RelaxDays = System.Text.Json.JsonSerializer.Serialize(days);
            await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.Ok(ToSprintDto(sp));
        });

        // ===== Sprint Goals =====
        var sgoals = app.MapGroup("/api/roadmaps/{roadmapId:guid}/sprints/{sprintId:guid}/goals").WithTags("SprintGoals");

        sgoals.MapGet("/", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var goals = await db.SprintGoals.AsNoTracking().Include(g => g.Logs)
                .Where(g => g.SprintId == sprintId).OrderBy(g => g.SortOrder).ToListAsync();
            return Results.Ok(goals.Select(g => new SprintGoalDto(g.Id, g.Title, g.Unit, g.TargetAmount,
                g.Description, g.SortOrder, Math.Round(g.Logs.Sum(l => l.Amount), 2))).ToList());
        });

        sgoals.MapPost("/", async (Guid roadmapId, Guid sprintId, CreateSprintGoalRequest req, RoadmapDbContext db) =>
        {
            var maxSort = await db.SprintGoals.Where(g => g.SprintId == sprintId).MaxAsync(g => (int?)g.SortOrder) ?? -1;
            var goal = new SprintGoal { Id = Guid.NewGuid(), SprintId = sprintId, Title = req.Title.Trim(),
                Unit = req.Unit, TargetAmount = req.TargetAmount, Description = req.Description, SortOrder = maxSort + 1 };
            db.SprintGoals.Add(goal); await db.SaveChangesAsync();
            return Results.Created("", new SprintGoalDto(goal.Id, goal.Title, goal.Unit, goal.TargetAmount, goal.Description, goal.SortOrder, 0));
        });

        sgoals.MapPut("/{goalId:guid}", async (Guid roadmapId, Guid sprintId, Guid goalId, UpdateSprintGoalRequest req, RoadmapDbContext db) =>
        {
            var goal = await db.SprintGoals.FirstOrDefaultAsync(g => g.Id == goalId && g.SprintId == sprintId);
            if (goal is null) return Results.NotFound();
            goal.Title = req.Title.Trim(); goal.Unit = req.Unit; goal.TargetAmount = req.TargetAmount; goal.Description = req.Description;
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        sgoals.MapDelete("/{goalId:guid}", async (Guid roadmapId, Guid sprintId, Guid goalId, RoadmapDbContext db) =>
        {
            var goal = await db.SprintGoals.FirstOrDefaultAsync(g => g.Id == goalId && g.SprintId == sprintId);
            if (goal is null) return Results.NotFound();
            db.SprintGoals.Remove(goal); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Log progress on a sprint goal
        sgoals.MapPost("/{goalId:guid}/log", async (Guid roadmapId, Guid sprintId, Guid goalId, LogSprintGoalRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(req.Date, out var pd)) return Results.BadRequest("Invalid date.");
            var goal = await db.SprintGoals.FirstOrDefaultAsync(g => g.Id == goalId && g.SprintId == sprintId);
            if (goal is null) return Results.NotFound();
            var log = new SprintGoalLog { Id = Guid.NewGuid(), SprintGoalId = goalId, Date = pd, Amount = req.Amount };
            db.SprintGoalLogs.Add(log); await db.SaveChangesAsync();
            return Results.Created("", log.Id);
        });

        // Delete a goal log
        sgoals.MapDelete("/{goalId:guid}/log/{logId:guid}", async (Guid roadmapId, Guid sprintId, Guid goalId, Guid logId, RoadmapDbContext db) =>
        {
            var log = await db.SprintGoalLogs.FirstOrDefaultAsync(l => l.Id == logId && l.SprintGoalId == goalId);
            if (log is null) return Results.NotFound();
            db.SprintGoalLogs.Remove(log); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // ===== Start Sprint — queue-aware snapshot with capping =====
        sprints.MapPost("/{sprintId:guid}/start", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.Include(s => s.PlanEntries).FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();
            if (sprint.IsStarted) return Results.BadRequest("Sprint already started");
            // No sprint starts without its experiences schedule — at least 2 a week.
            // …nor without its network schedule (a new person each week) and its habits to track.
            var (startRefusal, _, _, _) = await SprintNetwork.StartChecksAsync(db, sprint);
            if (startRefusal is not null) return Results.BadRequest(startRefusal);

            var allNodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId).OrderBy(n => n.SortOrder).ToListAsync();
            var blocks = await db.ScheduleBlocks.AsNoTracking().Include(sb => sb.Items).Where(sb => sb.RoadmapId == roadmapId).ToListAsync();
            var loggedBefore = await LoggedBeforeAsync(db, roadmapId, sprint.StartDate);

            var dates = new List<DateOnly>();
            for (var d = sprint.StartDate; d <= sprint.EndDate; d = d.AddDays(1)) dates.Add(d);

            var computed = ComputeSprintPlan(allNodes, blocks, dates, loggedBefore, ParseRelaxDays(sprint.RelaxDays));
            var entries = computed.Select(c => new SprintPlanEntry
            {
                Id = Guid.NewGuid(), SprintId = sprint.Id, NodeId = c.NodeId, BlockId = c.BlockId,
                CategoryId = null, Date = c.Date, StartMinute = c.StartMinute,
                DurationMinutes = c.DurationMinutes, PlannedUnits = c.PlannedUnits
            }).ToList();

            sprint.IsStarted = true;
            sprint.StartedAt = DateTime.UtcNow;
            // Freeze the inputs too: this plan is also the sprint's commitment, and it has to
            // stay recomputable from what was true right now, not from whatever changes later.
            sprint.PlanInputs = JsonSerializer.Serialize(await BuildPlanSnapshotAsync(db, sprint));
            db.SprintPlanEntries.AddRange(entries);
            await db.SaveChangesAsync();
            return Results.Ok(ToSprintDto(sprint));
        });

        // Re-freeze a sprint's commitment from today's inputs, with statuses rewound to the
        // sprint's first morning. A repair hatch, not part of the normal flow: the commitment is
        // meant to be frozen, and this deliberately replaces it. Needed when the frozen copy is
        // known to be wrong — a sprint whose inputs were captured mid-flight rather than at start.
        sprints.MapPost("/{sprintId:guid}/rebaseline", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();
            if (!sprint.IsStarted) return Results.BadRequest("Sprint has not been started.");

            var snap = await BuildPlanSnapshotAsync(db, sprint);
            sprint.PlanInputs = JsonSerializer.Serialize(snap);
            await db.SaveChangesAsync();

            var commitment = await ComputeCommitmentAsync(db, sprint, snap);
            var titles = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId)
                .Select(n => new { n.Id, n.Title }).ToDictionaryAsync(n => n.Id, n => n.Title);
            var blockNames = await db.ScheduleBlocks.AsNoTracking().Where(b => b.RoadmapId == roadmapId)
                .Select(b => new { b.Id, b.Name }).ToDictionaryAsync(b => b.Id, b => b.Name);
            return Results.Ok(new
            {
                sprint = ToSprintDto(sprint),
                // Pool sessions belong to a block, so the commitment lists the block by name
                // alongside the items — one line per thing that was on the hook.
                items = commitment.GroupBy(c => c.NodeId ?? c.BlockId ?? Guid.Empty).Select(g => new
                {
                    nodeId = g.First().NodeId,
                    blockId = g.First().BlockId,
                    title = g.First().BlockId is Guid bid
                        ? blockNames.GetValueOrDefault(bid, "?")
                        : titles.GetValueOrDefault(g.Key, "?"),
                    plannedUnits = Math.Round(g.Sum(c => c.PlannedUnits), 2),
                    sessions = g.Select(c => c.Date).Distinct().Count()
                }).OrderByDescending(x => x.plannedUnits).ToList()
            });
        });

        // The sprint's experiences schedule, week by week — what Start Sprint checks.
        sprints.MapGet("/{sprintId:guid}/experiences", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();
            return Results.Ok(await SprintExperiences.ComputeAsync(db, sprint.StartDate, sprint.EndDate));
        });

        // The sprint's network schedule, week by week — the other thing Start Sprint checks.
        sprints.MapGet("/{sprintId:guid}/network", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();
            return Results.Ok(await SprintNetwork.ComputeAsync(db, roadmapId, sprint.StartDate, sprint.EndDate));
        });

        sprints.MapGet("/{sprintId:guid}/plan", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();
            var entries = await db.SprintPlanEntries.AsNoTracking().Include(p => p.Node).Include(p => p.Block)
                .Where(p => p.SprintId == sprintId).OrderBy(p => p.Date).ThenBy(p => p.StartMinute).ToListAsync();
            return Results.Ok(entries.Select(p => new SprintPlanEntryDto(p.NodeId, p.BlockId,
                p.Node?.Title ?? p.Block?.Name ?? "?", p.Date.ToString("yyyy-MM-dd"), p.StartMinute,
                p.DurationMinutes, p.PlannedUnits)));
        });

        // ===== Performance — sprint-scoped. Draft sprints get projected plan, no actual data. =====
        sprints.MapGet("/{sprintId:guid}/performance", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();

            var dates = new List<DateOnly>();
            for (var d = sprint.StartDate; d <= sprint.EndDate; d = d.AddDays(1)) dates.Add(d);

            // Two different things, deliberately kept apart:
            //   planData  — the sprint's COMMITMENT. Frozen at Start Sprint and rebuilt only
            //               from corrected item sizes, so pace can neither create an obligation
            //               (going fast) nor erase one (going slow). This is what you are scored
            //               against.
            //   forecast  — the LIVING plan. Reacts to everything, and is used only to say when
            //               things are projected to finish.
            // Anything worked on that the commitment never included is bonus: it earns points
            // and owes none.
            List<(Guid? NodeId, Guid? BlockId, DateOnly Date, double PlannedUnits, int DurationMinutes)> planData;
            List<WorkLog> sprintLogs;
            var pointsPerUnit = new Dictionary<Guid, double>();
            List<SprintPlanEntry> forecast = [];
            // What each item already had behind it when the plan was drawn — the same figure the
            // plan capped itself against, so "did the plan cover the whole item" is exact.
            var loggedBeforePlan = new Dictionary<Guid, double>();

            if (sprint.IsStarted)
            {
                // Bound the commitment + logs to the sprint's CURRENT window so that editing
                // StartDate/EndDate after start reshapes Performance (out-of-window rows are
                // simply excluded, never deleted).
                var snap = await GetOrCapturePlanInputsAsync(db, sprint, persist: false);
                var commitment = snap is null ? [] : await ComputeCommitmentAsync(db, sprint, snap);
                planData = commitment
                    .Where(c => c.Date >= sprint.StartDate && c.Date <= sprint.EndDate)
                    .Select(c => (c.NodeId, c.BlockId, c.Date, c.PlannedUnits, c.DurationMinutes)).ToList();
                // Keyed by whatever the session belonged to — an item, or a pool block, whose
                // rate is the average frozen at Start Sprint.
                foreach (var c in commitment)
                    if ((c.NodeId ?? c.BlockId) is Guid key) pointsPerUnit[key] = c.PointsPerUnit;
                if (snap is not null)
                    foreach (var (id, amount) in snap.LoggedBefore)
                        if (Guid.TryParse(id, out var nid)) loggedBeforePlan[nid] = amount;

                forecast = await db.SprintPlanEntries.AsNoTracking()
                    .Where(p => p.SprintId == sprintId && p.Date >= sprint.StartDate && p.Date <= sprint.EndDate)
                    .OrderBy(p => p.Date).ToListAsync();
                sprintLogs = await db.WorkLogs.AsNoTracking()
                    .Where(w => w.SprintId == sprintId && w.Date >= sprint.StartDate && w.Date <= sprint.EndDate).ToListAsync();
            }
            else
            {
                // Draft — project the plan on-the-fly; commitment and forecast are the same thing
                var allNodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId).OrderBy(n => n.SortOrder).ToListAsync();
                var blocks = await db.ScheduleBlocks.AsNoTracking().Include(sb => sb.Items).Where(sb => sb.RoadmapId == roadmapId).ToListAsync();
                var loggedBefore = await LoggedBeforeAsync(db, roadmapId, sprint.StartDate);
                var computed = ComputeSprintPlan(allNodes, blocks, dates, loggedBefore, ParseRelaxDays(sprint.RelaxDays));
                planData = computed.Select(c => (c.NodeId, c.BlockId, c.Date, c.PlannedUnits, c.DurationMinutes)).ToList();
                foreach (var c in computed)
                    if ((c.NodeId ?? c.BlockId) is Guid key) pointsPerUnit[key] = c.PointsPerUnit;
                loggedBeforePlan = loggedBefore;
                sprintLogs = []; // no logs for draft
            }

            // Work inside a pool block belongs to the block's row, not to a row of its own: the
            // sprint committed to the block, and the items under it are interchangeable.
            var poolBlocks = await db.ScheduleBlocks.AsNoTracking().Include(b => b.Items)
                .Where(b => b.RoadmapId == roadmapId && b.Mode == ScheduleBlockMode.Pool).ToListAsync();
            var poolOfNode = new Dictionary<Guid, Guid>();
            foreach (var pb in poolBlocks)
                foreach (var pi in pb.Items) poolOfNode[pi.Id] = pb.Id;

            // Weighted sprints price each day's work by that day's re-split budget; null for
            // Fixed sprints and drafts, where nominal rates apply as always. Planned figures
            // are untouched either way — only the value of *done* work moves.
            var pricing = await ComputeWeightedPricingAsync(db, sprint);

            // Group by node
            var planByNode = planData.Where(p => p.NodeId.HasValue)
                .GroupBy(p => p.NodeId!.Value).ToDictionary(g => g.Key, g => g.ToList());
            var planByBlock = planData.Where(p => p.BlockId.HasValue)
                .GroupBy(p => p.BlockId!.Value).ToDictionary(g => g.Key, g => g.ToList());
            var poolLogs = sprintLogs.Where(w => poolOfNode.ContainsKey(w.NodeId)).ToList();
            var logsByNode = sprintLogs.Where(w => !poolOfNode.ContainsKey(w.NodeId))
                .GroupBy(w => w.NodeId).ToDictionary(g => g.Key, g => g.ToList());
            var forecastByNode = forecast.Where(p => p.NodeId.HasValue)
                .GroupBy(p => p.NodeId!.Value).ToDictionary(g => g.Key, g => g.ToList());
            // Committed items stay listed even if never touched — a dropped commitment must stay
            // visible. Bonus items appear once there is work to show for them.
            var nodeIds = planByNode.Keys.Union(logsByNode.Keys).ToHashSet();

            // Load node metadata
            var nodeLookup = new Dictionary<Guid, RoadmapNode>();
            if (nodeIds.Count > 0)
            {
                var loaded = await db.Nodes.AsNoTracking().Where(n => nodeIds.Contains(n.Id)).ToListAsync();
                nodeLookup = loaded.ToDictionary(n => n.Id);
            }

            var items = new List<PerformanceItemDto>();
            var dailyPointsMap = dates.ToDictionary(d => d, _ => 0.0);
            // The same earnings, split by where they came from. Everything goes through Earn, so
            // the parts cannot drift from the total they are parts of.
            const int BSchedule = 0, BGoals = 1, BHabits = 2, BOther = 3;
            var dailySplitMap = dates.ToDictionary(d => d, _ => new double[4]);
            bool Earn(DateOnly d, double pts, int bucket)
            {
                if (!dailyPointsMap.ContainsKey(d)) return false;
                dailyPointsMap[d] += pts;
                dailySplitMap[d][bucket] += pts;
                return true;
            }
            // What the plan asked for on each day — the denominator of overall progress, and the
            // sprint's Planned Pts. Only scheduled work counts: habits, tasks, custom logs and
            // goals are all earned without ever having been planned in points.
            var dailyPlannedMap = dates.ToDictionary(d => d, _ => 0.0);
            var today = AppClock.Today();

            // First pass: compute per-item planned/done points
            var itemDataList = new List<(Guid NodeId, RoadmapNode Node, double TotalPlannedPts, double TotalDonePts, int Sessions,
                double TotalPlannedUnits, double TotalDoneUnits, double TotalMins,
                List<(DateOnly Date, double PlannedPts)> DailyPlan, List<(DateOnly Date, double DonePts)> DailyDone)>();

            double grandTotalPlannedPts = 0;

            foreach (var nodeId in nodeIds)
            {
                if (!nodeLookup.TryGetValue(nodeId, out var node)) continue;
                // Points-per-unit is frozen with the commitment, so re-pricing an item mid-sprint
                // cannot retroactively change what the sprint was worth.
                var ppu = pointsPerUnit.TryGetValue(nodeId, out var frozenPpu) ? frozenPpu : node.PointsPerUnit ?? 0;

                var nodePlan = planByNode.GetValueOrDefault(nodeId, []);
                var nodeLogs = logsByNode.GetValueOrDefault(nodeId, []);

                double LogPts(WorkLog w) => pricing?.LogPoints(w.NodeId, w.Date, w.Amount, ppu) ?? w.Amount * ppu;

                var totalPlannedUnits = nodePlan.Sum(p => p.PlannedUnits);
                var totalDoneUnits = nodeLogs.Sum(w => w.Amount);
                var totalPlannedPts = totalPlannedUnits * ppu;
                var totalDonePts = nodeLogs.Sum(LogPts);
                var sessions = nodePlan.Select(p => p.Date).Distinct().Count();
                var totalMins = nodePlan.Sum(p => (double)p.DurationMinutes);

                var dailyPlan = dates.Select(d => (Date: d, PlannedPts: nodePlan.Where(p => p.Date == d).Sum(p => p.PlannedUnits) * ppu)).ToList();
                var dailyDone = dates.Select(d => (Date: d, DonePts: nodeLogs.Where(w => w.Date == d).Sum(LogPts))).ToList();

                grandTotalPlannedPts += totalPlannedPts;
                itemDataList.Add((nodeId, node, totalPlannedPts, totalDonePts, sessions, totalPlannedUnits, totalDoneUnits, totalMins, dailyPlan, dailyDone));

                foreach (var log in nodeLogs) Earn(log.Date, LogPts(log), BSchedule);
                foreach (var (d, pts) in dailyPlan) if (dailyPlannedMap.ContainsKey(d)) dailyPlannedMap[d] += pts;
            }

            // Second pass: build items with per-item cumulative % (points-based relative to item's own planned points)
            foreach (var (nodeId, node, totalPlannedPts, totalDonePts, sessions, totalPlannedUnits, totalDoneUnits, totalMins, dailyPlan, dailyDone) in itemDataList)
            {
                // No commitment for this item — it was pulled in by pace alone, so it is bonus:
                // it earns points and owes none. Its curve is drawn against its own output so
                // the shape is still readable, with no ideal line to fall short of.
                var isBonus = totalPlannedPts <= 0 && totalDonePts > 0;
                var denom = isBonus ? totalDonePts : totalPlannedPts;

                var dailyCum = new List<DailyCumulativeDto>();
                double runningDonePts = 0;
                double runningPlannedPts = 0;

                for (int di = 0; di < dates.Count; di++)
                {
                    runningDonePts += dailyDone[di].DonePts;
                    runningPlannedPts += dailyPlan[di].PlannedPts;

                    var actualPct = denom > 0 ? Math.Round(runningDonePts / denom * 100, 1) : 0;
                    var idealPct = totalPlannedPts > 0 ? Math.Round(runningPlannedPts / totalPlannedPts * 100, 1) : 0;
                    dailyCum.Add(new DailyCumulativeDto(dates[di].ToString("yyyy-MM-dd"), actualPct, idealPct));
                }

                // Projected completion comes from the LIVING forecast, not the commitment —
                // "when will this finish" is a forecasting question, and the forecast is what
                // knows about the pace you are actually going.
                var willComplete = false;
                string? projectedDate = null;
                if (node.Status == ActionItemStatus.Completed)
                {
                    willComplete = true;
                    var completedNodeLogs = logsByNode.GetValueOrDefault(nodeId, []);
                    projectedDate = completedNodeLogs.OrderByDescending(w => w.Date).FirstOrDefault()?.Date.ToString("yyyy-MM-dd");
                }
                else if (node.TotalSize.HasValue && node.TotalSize.Value > 0)
                {
                    var totalLogged = await db.WorkLogs.AsNoTracking().Where(w => w.NodeId == nodeId).SumAsync(w => w.Amount);
                    var projSource = sprint.IsStarted
                        ? forecastByNode.GetValueOrDefault(nodeId, []).OrderBy(p => p.Date)
                            .Select(p => (p.Date, p.PlannedUnits)).ToList()
                        : planByNode.GetValueOrDefault(nodeId, []).OrderBy(p => p.Date)
                            .Select(p => (p.Date, p.PlannedUnits)).ToList();
                    var loggedToday = logsByNode.GetValueOrDefault(nodeId, [])
                        .Where(w => w.Date == today).Sum(w => w.Amount);
                    (willComplete, projectedDate) = ProjectCompletion(
                        node.TotalSize.Value, totalLogged, loggedToday, projSource,
                        sprint.IsStarted ? today : null);

                    // ...but the sprint only *promises* what its commitment covers. The plan is
                    // capped at what was left of the item when it was drawn, so falling short of
                    // the item's size means the sprint never planned to finish it. Beating the
                    // plan can still finish it early — it just isn't something this sprint
                    // undertook, so it is not advertised here, exactly as bonus work isn't.
                    var coveredByPlan = loggedBeforePlan.GetValueOrDefault(nodeId, 0) + totalPlannedUnits
                        >= node.TotalSize.Value - 0.01;
                    willComplete &= coveredByPlan;
                }

                items.Add(new PerformanceItemDto(nodeId, node.Title, node.Unit, node.TotalSize, node.UnitsPerHour, node.PointsPerUnit,
                    sessions, Math.Round(totalPlannedUnits, 1), Math.Round(totalDoneUnits, 1),
                    Math.Round(totalPlannedPts, 1), Math.Round(totalDonePts, 1), Math.Round(totalMins, 0),
                    // Bonus work is never advertised as "completing this sprint" — it was never promised.
                    willComplete && !isBonus, projectedDate, dailyCum,
                    node.Status == ActionItemStatus.Completed, isBonus));
            }

            // ===== Pool blocks =====
            // One row per pool block, measured in hours — its items have no unit in common.
            // Planned is the block's own commitment: the hours it was given, priced at the
            // average points-per-hour frozen at Start Sprint, because no item was ever named.
            // Done converts each member's logged units back to hours at that member's rate.
            // Earned is what its members actually took, each priced at its *own* rate — the same
            // figure the day view and the daily-points total use; only the plan uses an average.
            // The per-item breakdown underneath keeps the real units, which is where they mean
            // something.
            var poolIds = planByBlock.Keys
                .Union(poolLogs.Select(w => poolOfNode[w.NodeId]))
                .Distinct().ToList();
            foreach (var poolId in poolIds)
            {
                var block = poolBlocks.FirstOrDefault(b => b.Id == poolId);
                if (block is null) continue;

                var blockPlan = planByBlock.GetValueOrDefault(poolId, []);
                var avgPph = pointsPerUnit.GetValueOrDefault(poolId, 0);
                var memberLogs = poolLogs.Where(w => poolOfNode[w.NodeId] == poolId).ToList();
                var memberById = block.Items.ToDictionary(i => i.Id);
                double MemberPpu(Guid id) => memberById.TryGetValue(id, out var m) ? m.PointsPerUnit ?? 0 : 0;
                double ToHours(Guid id, double units) =>
                    memberById.TryGetValue(id, out var m) ? UnitsToHours(m, units) : 0;

                // Weighted mode prices a member's hours at the block's day price; Fixed keeps
                // each member's own nominal rate.
                double PoolLogPts(WorkLog w) =>
                    pricing?.LogPoints(w.NodeId, w.Date, w.Amount, MemberPpu(w.NodeId))
                    ?? w.Amount * MemberPpu(w.NodeId);

                var poolPlannedHours = blockPlan.Sum(p => p.PlannedUnits);
                var poolPlannedPts = poolPlannedHours * avgPph;
                var poolDoneHours = memberLogs.Sum(w => ToHours(w.NodeId, w.Amount));
                var poolDonePts = memberLogs.Sum(PoolLogPts);
                grandTotalPlannedPts += poolPlannedPts;

                foreach (var log in memberLogs) Earn(log.Date, PoolLogPts(log), BSchedule);

                // Same curve as an item's: actual against the block's commitment, ideal against
                // the shape of that commitment. A pool with no commitment is bonus, so it is
                // drawn against its own output instead.
                var poolIsBonus = poolPlannedPts <= 0 && poolDonePts > 0;
                var poolDenom = poolIsBonus ? poolDonePts : poolPlannedPts;
                var poolCum = new List<DailyCumulativeDto>();
                double runPlanned = 0, runDone = 0;
                foreach (var d in dates)
                {
                    var dayPlanned = blockPlan.Where(p => p.Date == d).Sum(p => p.PlannedUnits) * avgPph;
                    dailyPlannedMap[d] += dayPlanned;
                    runPlanned += dayPlanned;
                    runDone += memberLogs.Where(w => w.Date == d).Sum(PoolLogPts);
                    poolCum.Add(new DailyCumulativeDto(d.ToString("yyyy-MM-dd"),
                        poolDenom > 0 ? Math.Round(runDone / poolDenom * 100, 1) : 0,
                        poolPlannedPts > 0 ? Math.Round(runPlanned / poolPlannedPts * 100, 1) : 0));
                }

                // The breakdown behind the row: every member that was worked, plus the ones still
                // in play that were not, so an untouched item is visible rather than absent.
                var breakdownIds = memberLogs.Select(w => w.NodeId)
                    .Union(block.Items.Where(i => i.IsActiveInBlock && i.IsActionable).Select(i => i.Id))
                    .Distinct().ToList();
                var poolItems = new List<PerformanceItemDto>();
                foreach (var mid in breakdownIds)
                {
                    if (!memberById.TryGetValue(mid, out var member)) continue;
                    var mLogs = memberLogs.Where(w => w.NodeId == mid).ToList();
                    var mPpu = member.PointsPerUnit ?? 0;
                    var mDoneUnits = mLogs.Sum(w => w.Amount);
                    var mDonePts = mLogs.Sum(PoolLogPts);
                    double mRun = 0;
                    var mCum = dates.Select(d =>
                    {
                        mRun += mLogs.Where(w => w.Date == d).Sum(PoolLogPts);
                        return new DailyCumulativeDto(d.ToString("yyyy-MM-dd"),
                            mDonePts > 0 ? Math.Round(mRun / mDonePts * 100, 1) : 0, 0);
                    }).ToList();

                    poolItems.Add(new PerformanceItemDto(member.Id, member.Title, member.Unit,
                        member.TotalSize, member.UnitsPerHour, member.PointsPerUnit,
                        // Nothing was committed per item inside a pool, so sessions/planned are 0.
                        0, 0, Math.Round(mDoneUnits, 1), 0, Math.Round(mDonePts, 1), 0,
                        false, null, mCum, member.Status == ActionItemStatus.Completed));
                }
                poolItems = [.. poolItems.OrderByDescending(i => i.EarnedPoints).ThenBy(i => i.Title)];

                items.Add(new PerformanceItemDto(block.Id, block.Name, PoolUnit,
                    null, 1, avgPph > 0 ? avgPph : null,
                    blockPlan.Select(p => p.Date).Distinct().Count(),
                    Math.Round(poolPlannedHours, 1), Math.Round(poolDoneHours, 1),
                    Math.Round(poolPlannedPts, 1), Math.Round(poolDonePts, 1),
                    Math.Round(blockPlan.Sum(p => (double)p.DurationMinutes), 0),
                    // A pool has no single finish line, so it never advertises a completion date.
                    false, null, poolCum, false, poolIsBonus, true, poolItems));
            }

            // Add habit points: +2 for checked, -2 for missed (strictly past days only)
            var sprintHabits = await db.SprintHabits.AsNoTracking().Include(sh => sh.Checks)
                .Where(sh => sh.SprintId == sprintId && !sh.IsPaused).ToListAsync();
            double totalHabitEarnedPts = 0;
            foreach (var d in dates)
            {
                foreach (var sh in sprintHabits)
                {
                    // Nothing planned here. A habit is worth ±2 a day when it lands, but the
                    // sprint's plan is its scheduled work, so a habit can only ever move the
                    // earned side.
                    var check = sh.Checks.FirstOrDefault(c => c.Date == d);
                    if (check?.IsChecked == true)
                    {
                        Earn(d, 2, BHabits);
                        totalHabitEarnedPts += 2;
                    }
                    else if (d < today) // only penalize days that have fully passed
                    {
                        Earn(d, -2, BHabits);
                        totalHabitEarnedPts -= 2;
                    }
                }
            }

            // Add completed task points (earned only, NOT planned)
            var completedTasks = await db.SingleTasks.AsNoTracking()
                .Where(t => t.RoadmapId == roadmapId && t.IsCompleted && t.CompletedDate.HasValue
                    && t.CompletedDate >= sprint.StartDate && t.CompletedDate <= sprint.EndDate)
                .ToListAsync();
            double totalTaskEarnedPts = 0;
            foreach (var ct in completedTasks)
            {
                var taskPts = Math.Floor(ct.EstimatedHours * 2);
                totalTaskEarnedPts += taskPts;
                if (ct.CompletedDate.HasValue) Earn(ct.CompletedDate.Value, taskPts, BOther);
            }

            // Add custom log points (earned only, not planned)
            var customLogs = await db.CustomLogs.AsNoTracking()
                .Where(c => c.RoadmapId == roadmapId && c.Date >= sprint.StartDate && c.Date <= sprint.EndDate)
                .ToListAsync();
            double totalCustomPts = 0;
            foreach (var cl in customLogs)
            {
                totalCustomPts += cl.Points;
                Earn(cl.Date, cl.Points, BOther);
            }
            var customLogDtos = customLogs.Select(c => new CustomLogDto(c.Id, c.Title, c.Points, c.Date.ToString("yyyy-MM-dd"), c.Note)).ToList();

            // Done experiences: SprintExperiences.PointsPerDone each, on their start date (earned only, not planned)
            var experienceSchedule = await SprintExperiences.ComputeAsync(db, sprint.StartDate, sprint.EndDate);
            foreach (var doneExp in experienceSchedule.Weeks.SelectMany(w => w.Experiences).Where(x => x.Status == "done"))
                Earn(DateOnly.Parse(doneExp.Date), SprintExperiences.PointsPerDone, BOther);
            double totalExperiencePts = experienceSchedule.EarnedPoints;

            var grandPlanned = items.Sum(i => i.PlannedPoints);
            var grandEarned = items.Sum(i => i.EarnedPoints) + totalHabitEarnedPts + totalTaskEarnedPts + totalCustomPts
                + totalExperiencePts;

            var ctDtos = completedTasks.Select(t => new CompletedTaskDto(t.Id, t.Title, t.Priority.ToString(),
                t.EstimatedHours, Math.Floor(t.EstimatedHours * 2), t.CompletedDate!.Value.ToString("yyyy-MM-dd"))).ToList();

            // Category time breakdown — hierarchical, every category gets accumulated time from descendants
            var allNodesForCat = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId).ToListAsync();
            var nodeLk = allNodesForCat.ToDictionary(n => n.Id);

            // Map each item to all its ancestor category IDs
            var catAccum = new Dictionary<Guid, (double Minutes, double Points)>();
            foreach (var item in items)
            {
                if (!nodeLk.TryGetValue(item.NodeId, out var node)) continue;
                var totalMins = planData.Where(p => p.NodeId == item.NodeId).Sum(p => (double)p.DurationMinutes);
                // Walk up the parent chain, accumulating to every ancestor category
                var cur = node;
                while (cur.ParentId.HasValue && nodeLk.TryGetValue(cur.ParentId.Value, out var parent))
                {
                    if (!parent.IsActionable) // it's a category
                    {
                        if (!catAccum.ContainsKey(parent.Id)) catAccum[parent.Id] = (0, 0);
                        var prev = catAccum[parent.Id];
                        catAccum[parent.Id] = (prev.Minutes + totalMins, prev.Points + item.PlannedPoints);
                    }
                    cur = parent;
                }
                // Items at root level
                if (!node.ParentId.HasValue || !nodeLk.ContainsKey(node.ParentId.Value))
                {
                    var uncatId = Guid.Empty;
                    if (!catAccum.ContainsKey(uncatId)) catAccum[uncatId] = (0, 0);
                    var prev2 = catAccum[uncatId];
                    catAccum[uncatId] = (prev2.Minutes + totalMins, prev2.Points + item.PlannedPoints);
                }
            }

            // Build hierarchical DTOs
            List<CategoryTimeDto> BuildCatTree(Guid? parentId, int depth)
            {
                var result = new List<CategoryTimeDto>();
                var cats = allNodesForCat.Where(n => !n.IsActionable && n.ParentId == parentId).OrderByDescending(n => catAccum.GetValueOrDefault(n.Id).Minutes);
                foreach (var cat in cats)
                {
                    if (!catAccum.ContainsKey(cat.Id)) continue; // skip categories with no planned time
                    var (mins, pts) = catAccum[cat.Id];
                    var children = BuildCatTree(cat.Id, depth + 1);
                    result.Add(new CategoryTimeDto(cat.Title, Math.Round(mins, 1), Math.Round(pts, 1), depth, children));
                }
                return result;
            }
            var catDtos = BuildCatTree(null, 0);

            // Sprint goals
            var sprintGoals = await db.SprintGoals.AsNoTracking().Include(g => g.Logs)
                .Where(g => g.SprintId == sprintId).OrderBy(g => g.SortOrder).ToListAsync();
            var goalDtos = sprintGoals.Select(g => new SprintGoalDto(g.Id, g.Title, g.Unit, g.TargetAmount,
                g.Description, g.SortOrder, Math.Round(g.Logs.Sum(l => l.Amount), 2))).ToList();

            // Add sprint goal log amounts to daily points and earned total
            double totalSprintGoalPts = 0;
            foreach (var goal in sprintGoals)
            {
                foreach (var log in goal.Logs)
                    if (Earn(log.Date, log.Amount, BGoals))
                        totalSprintGoalPts += log.Amount;
            }
            grandEarned += totalSprintGoalPts;

            // Reaching a sprint goal pays a flat bonus on the day it was reached, on top of the
            // amounts logged along the way. Earned only, never planned — like a completed task,
            // it is upside you cannot fall short of.
            double totalGoalBonusPts = 0;
            foreach (var goal in sprintGoals)
            {
                if (goal.TargetAmount <= 0) continue;
                double cumulative = 0;
                foreach (var log in goal.Logs.OrderBy(l => l.Date))
                {
                    cumulative += log.Amount;
                    if (cumulative < goal.TargetAmount) continue;
                    if (Earn(log.Date, GoalBonusPoints, BGoals))
                        totalGoalBonusPts += GoalBonusPoints;
                    break;
                }
            }
            grandEarned += totalGoalBonusPts;

            // Overall progress, day by day. Everything the sprint counts as earned goes into the
            // running total — items, pools, habits, tasks, custom logs, goal logs and their
            // bonuses — while the plan's running total carries only what was actually committed
            // to a day.
            //
            // Both are then divided by the same number: the sprint's plan in full. One
            // denominator for every percentage is what makes the two comparable at a glance —
            // the plan's own curve reaches 100 on the last day, and how far the earned curve
            // trails it is the shortfall. Dividing each day by its own plan-to-date instead would
            // pin the plan at a flat 100 and throw that shape away.
            //
            // Days after today are flagged, not dropped: the plan ahead is worth drawing, but
            // nothing can have been earned there yet.
            var sprintPlannedPts = dates.Sum(d => dailyPlannedMap[d]);
            var dailyProgress = new List<DailyProgressDto>();
            double cumEarned = 0, cumPlanned = 0;
            var cumSplit = new double[4];
            foreach (var d in dates)
            {
                cumEarned += dailyPointsMap[d];
                cumPlanned += dailyPlannedMap[d];
                for (var b = 0; b < cumSplit.Length; b++) cumSplit[b] += dailySplitMap[d][b];
                dailyProgress.Add(new DailyProgressDto(
                    d.ToString("yyyy-MM-dd"),
                    Math.Round(cumEarned, 1),
                    Math.Round(cumPlanned, 1),
                    sprintPlannedPts > 0 ? Math.Round(cumEarned / sprintPlannedPts * 100, 1) : 0,
                    sprintPlannedPts > 0 ? Math.Round(cumPlanned / sprintPlannedPts * 100, 1) : 0,
                    Math.Round(cumSplit[BSchedule], 1),
                    Math.Round(cumSplit[BGoals], 1),
                    Math.Round(cumSplit[BHabits], 1),
                    Math.Round(cumSplit[BOther], 1),
                    d > today));
            }

            return Results.Ok(new PerformanceSummaryDto(items, Math.Round(grandPlanned, 1),
                Math.Round(grandEarned, 1),
                dates.Select(d => new DailyPointsDto(d.ToString("yyyy-MM-dd"), Math.Round(dailyPointsMap[d], 1))).ToList(),
                dailyProgress,
                ctDtos, customLogDtos, catDtos, goalDtos, Math.Round(totalGoalBonusPts, 1),
                sprint.ScoringMode.ToString(),
                experienceSchedule,
                await SprintNetwork.ComputeAsync(db, roadmapId, sprint.StartDate, sprint.EndDate)));
        });

        // ===== Work Logs (sprint-scoped) =====
        var wl = app.MapGroup("/api/roadmaps/{roadmapId:guid}/worklogs").WithTags("WorkLogs");

        wl.MapGet("/{date}", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var logs = await db.WorkLogs.AsNoTracking().Include(w => w.Node)
                .Where(w => w.RoadmapId == roadmapId && w.Date == pd).OrderBy(w => w.CreatedAt).ToListAsync();
            return Results.Ok(logs.Select(w => new WorkLogDto(w.Id, w.NodeId, w.Node.Title, w.Date.ToString("yyyy-MM-dd"), w.Amount, w.Node.Unit, w.Note)));
        });

        wl.MapPost("/", async (Guid roadmapId, LogWorkRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(req.Date, out var pd)) return Results.BadRequest("Invalid date.");
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == req.NodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound(); if (!node.IsActionable) return Results.BadRequest("Not actionable");

            // Find sprint covering this date
            var sprint = await db.Sprints.FirstOrDefaultAsync(s => s.RoadmapId == roadmapId && s.StartDate <= pd && s.EndDate >= pd && s.IsStarted);
            if (sprint is null) return Results.BadRequest("No active sprint covers this date. Start a sprint first.");

            var ex = await db.WorkLogs.FirstOrDefaultAsync(w => w.SprintId == sprint.Id && w.NodeId == req.NodeId && w.Date == pd);
            if (ex != null) { ex.Amount += req.Amount; ex.Note = req.Note ?? ex.Note; }
            else db.WorkLogs.Add(new WorkLog { Id = Guid.NewGuid(), RoadmapId = roadmapId, SprintId = sprint.Id,
                NodeId = req.NodeId, Date = pd, Amount = req.Amount, Note = req.Note });
            await db.SaveChangesAsync();

            if (node.TotalSize.HasValue && node.Status != ActionItemStatus.Completed)
            {
                var totalLogged = await db.WorkLogs.Where(w => w.NodeId == node.Id).SumAsync(w => w.Amount);
                if (totalLogged >= node.TotalSize.Value)
                {
                    var oldStatus = node.Status;
                    node.Status = ActionItemStatus.Completed;
                    db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = roadmapId, NodeId = node.Id, OldStatus = oldStatus, NewStatus = ActionItemStatus.Completed, Trigger = "auto_completed" });
                    await ActivateNextInQueue(db, node);
                    await db.SaveChangesAsync();
                }
            }
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        wl.MapPut("/{logId:guid}", async (Guid roadmapId, Guid logId, UpdateWorkLogRequest req, RoadmapDbContext db) =>
        {
            var log = await db.WorkLogs.FirstOrDefaultAsync(w => w.Id == logId && w.RoadmapId == roadmapId);
            if (log is null) return Results.NotFound();
            log.Amount = req.Amount; log.Note = req.Note;
            await db.SaveChangesAsync();
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == log.NodeId);
            if (node is not null && node.TotalSize.HasValue)
            {
                var total = await db.WorkLogs.Where(w => w.NodeId == node.Id).SumAsync(w => w.Amount);
                if (total >= node.TotalSize.Value && node.Status != ActionItemStatus.Completed)
                {
                    var old = node.Status; node.Status = ActionItemStatus.Completed;
                    db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = roadmapId, NodeId = node.Id, OldStatus = old, NewStatus = ActionItemStatus.Completed, Trigger = "auto_completed" });
                    await ActivateNextInQueue(db, node);
                }
                else if (total < node.TotalSize.Value && node.Status == ActionItemStatus.Completed)
                {
                    node.Status = ActionItemStatus.Active;
                    db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = roadmapId, NodeId = node.Id, OldStatus = ActionItemStatus.Completed, NewStatus = ActionItemStatus.Active, Trigger = "auto_reverted" });
                }
                await db.SaveChangesAsync();
            }
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        wl.MapDelete("/{logId:guid}", async (Guid roadmapId, Guid logId, RoadmapDbContext db) =>
        {
            var log = await db.WorkLogs.FirstOrDefaultAsync(w => w.Id == logId && w.RoadmapId == roadmapId);
            if (log is null) return Results.NotFound();
            var nodeId = log.NodeId; db.WorkLogs.Remove(log); await db.SaveChangesAsync();
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId);
            if (node is not null && node.Status == ActionItemStatus.Completed && node.TotalSize.HasValue)
            {
                var total = await db.WorkLogs.Where(w => w.NodeId == nodeId).SumAsync(w => w.Amount);
                if (total < node.TotalSize.Value)
                {
                    node.Status = ActionItemStatus.Active;
                    db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = roadmapId, NodeId = nodeId, OldStatus = ActionItemStatus.Completed, NewStatus = ActionItemStatus.Active, Trigger = "auto_reverted" });
                    await db.SaveChangesAsync();
                }
            }
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        // ===== Week Plans (sprint-scoped) =====
        var weeks = app.MapGroup("/api/roadmaps/{roadmapId:guid}/weekplan").WithTags("WeekPlans");

        weeks.MapGet("/{date}", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var dayOfWeek = ((int)pd.DayOfWeek + 6) % 7;
            var monday = pd.AddDays(-dayOfWeek); var sunday = monday.AddDays(6);

            // Find sprint covering this week
            var sprint = await db.Sprints.AsNoTracking().Where(s => s.RoadmapId == roadmapId && s.IsStarted && s.StartDate <= sunday && s.EndDate >= monday).FirstOrDefaultAsync();
            if (sprint is null)
                return Results.Ok(new { noSprint = true });

            var plan = await db.WeekPlans.Include(w => w.CustomGoals.OrderBy(g => g.SortOrder))
                .FirstOrDefaultAsync(w => w.RoadmapId == roadmapId && w.WeekStart == monday);
            if (plan is null) { plan = new WeekPlan { Id = Guid.NewGuid(), RoadmapId = roadmapId, WeekStart = monday }; db.WeekPlans.Add(plan); await db.SaveChangesAsync(); plan.CustomGoals = []; }

            // Get sprint plan entries for this week
            var weekDates = Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).Where(d => d >= sprint.StartDate && d <= sprint.EndDate).ToList();
            var planEntries = await db.SprintPlanEntries.AsNoTracking().Include(p => p.Node).Include(p => p.Block)
                .Where(p => p.SprintId == sprint.Id && weekDates.Contains(p.Date)).ToListAsync();
            var weekLogs = await db.WorkLogs.AsNoTracking()
                .Where(w => w.SprintId == sprint.Id && weekDates.Contains(w.Date)).ToListAsync();

            // Aggregate by node — with sprint-level completion projections
            var nodeIds = planEntries.Where(p => p.NodeId.HasValue).Select(p => p.NodeId!.Value).Distinct().ToList();
            var allSprintPlan = await db.SprintPlanEntries.AsNoTracking().Include(p => p.Node)
                .Where(p => p.SprintId == sprint.Id).OrderBy(p => p.Date).ToListAsync();
            var allTimeLogs = await db.WorkLogs.AsNoTracking().Where(w => nodeIds.Contains(w.NodeId))
                .GroupBy(w => w.NodeId).Select(g => new { g.Key, Total = g.Sum(w => w.Amount) })
                .ToDictionaryAsync(x => x.Key, x => x.Total);
            // Today's own logs, which the projection must not count twice against today's plan.
            // The week being viewed is not necessarily the current one, so read them directly.
            var todayLocal = AppClock.Today();
            var todayLogs = await db.WorkLogs.AsNoTracking()
                .Where(w => nodeIds.Contains(w.NodeId) && w.Date == todayLocal)
                .GroupBy(w => w.NodeId).Select(g => new { g.Key, Total = g.Sum(w => w.Amount) })
                .ToDictionaryAsync(x => x.Key, x => x.Total);
            // The sprint's commitment, to keep "completing this sprint" meaning the same thing
            // here as it does in Performance: promised by the plan, not merely reachable at pace.
            var weekSnap = await GetOrCapturePlanInputsAsync(db, sprint, persist: false);
            var weekCommitment = weekSnap is null ? [] : await ComputeCommitmentAsync(db, sprint, weekSnap);
            var committedUnits = weekCommitment
                .Where(c => c.Date >= sprint.StartDate && c.Date <= sprint.EndDate)
                .Where(c => c.NodeId.HasValue)
                .GroupBy(c => c.NodeId!.Value).ToDictionary(g => g.Key, g => g.Sum(c => c.PlannedUnits));
            var loggedBeforeSprint = new Dictionary<Guid, double>();
            if (weekSnap is not null)
                foreach (var (id, amount) in weekSnap.LoggedBefore)
                    if (Guid.TryParse(id, out var snapNid)) loggedBeforeSprint[snapNid] = amount;

            var scheduledItems = nodeIds.Select(nid =>
            {
                var nodePlan = planEntries.Where(p => p.NodeId == nid).ToList();
                var first = nodePlan.First();
                var sessions = nodePlan.Select(p => p.Date).Distinct().Count();
                var planned = nodePlan.Sum(p => p.PlannedUnits);
                var logged = weekLogs.Where(w => w.NodeId == nid).Sum(w => w.Amount);
                var totalSize = first.Node!.TotalSize;
                var totalLogged = allTimeLogs.GetValueOrDefault(nid, 0);

                // Project completion across the full sprint
                var willComplete = false;
                string? projDate = null;
                if (first.Node!.Status == ActionItemStatus.Completed)
                {
                    willComplete = true;
                    projDate = weekLogs.Where(w => w.NodeId == nid).OrderByDescending(w => w.Date).FirstOrDefault()?.Date.ToString("yyyy-MM-dd");
                }
                else if (totalSize.HasValue && totalSize.Value > 0)
                {
                    (willComplete, projDate) = ProjectCompletion(totalSize.Value, totalLogged,
                        todayLogs.GetValueOrDefault(nid, 0),
                        allSprintPlan.Where(p => p.NodeId == nid).Select(p => (p.Date, p.PlannedUnits)),
                        todayLocal);
                    // Only what the sprint actually promised — see the Performance endpoint.
                    willComplete &= loggedBeforeSprint.GetValueOrDefault(nid, 0)
                        + committedUnits.GetValueOrDefault(nid, 0) >= totalSize.Value - 0.01;
                }

                return new WeekScheduledItemDto(nid, first.Node!.Title, first.Node.Unit, first.Node.UnitsPerHour,
                    sessions, Math.Round(planned, 1), Math.Round(logged, 1),
                    totalSize, Math.Round(totalLogged, 1), willComplete, projDate,
                    first.Node.Status == ActionItemStatus.Completed);
            }).ToList();

            // Pool blocks sit in the week as themselves, in hours — the sessions were promised to
            // the block, and the week's logged figure is its members' work converted to hours at
            // their own rates. There is no single item to project a finish for, so they never
            // claim to complete.
            var weekPoolMembers = await db.Nodes.AsNoTracking()
                .Where(n => n.RoadmapId == roadmapId && n.ScheduleBlockId != null)
                .Select(n => new { n.Id, n.UnitsPerHour, BlockId = n.ScheduleBlockId!.Value }).ToListAsync();
            var weekPoolOfNode = weekPoolMembers.ToDictionary(x => x.Id, x => x);
            foreach (var g in planEntries.Where(p => p.BlockId.HasValue).GroupBy(p => p.BlockId!.Value))
            {
                var loggedHours = weekLogs
                    .Where(w => weekPoolOfNode.TryGetValue(w.NodeId, out var m) && m.BlockId == g.Key)
                    .Sum(w => weekPoolOfNode[w.NodeId].UnitsPerHour is > 0
                        ? w.Amount / weekPoolOfNode[w.NodeId].UnitsPerHour!.Value : 0);
                scheduledItems.Add(new WeekScheduledItemDto(g.Key, g.First().Block?.Name ?? "?", PoolUnit, 1,
                    g.Select(p => p.Date).Distinct().Count(), Math.Round(g.Sum(p => p.PlannedUnits), 1),
                    Math.Round(loggedHours, 1), null, Math.Round(loggedHours, 1), false, null));
            }

            // Completed tasks this week
            var completedTasks = await db.SingleTasks.AsNoTracking()
                .Where(t => t.RoadmapId == roadmapId && t.IsCompleted && t.CompletedDate.HasValue
                    && weekDates.Contains(t.CompletedDate.Value))
                .OrderBy(t => t.CompletedDate).ToListAsync();
            var ctDtos = completedTasks.Select(t => new CompletedTaskDto(t.Id, t.Title, t.Priority.ToString(),
                t.EstimatedHours, Math.Floor(t.EstimatedHours * 2), t.CompletedDate!.Value.ToString("yyyy-MM-dd"))).ToList();

            // Custom logs this week
            var weekCustomLogs = await db.CustomLogs.AsNoTracking()
                .Where(c => c.RoadmapId == roadmapId && weekDates.Contains(c.Date))
                .OrderBy(c => c.Date).ToListAsync();
            var clDtos = weekCustomLogs.Select(c => new CustomLogDto(c.Id, c.Title, c.Points, c.Date.ToString("yyyy-MM-dd"), c.Note)).ToList();

            // Sprint goals for linking
            var sprintGoals = await db.SprintGoals.AsNoTracking().Include(g => g.Logs)
                .Where(g => g.SprintId == sprint.Id).OrderBy(g => g.SortOrder).ToListAsync();
            var sgLookup = sprintGoals.ToDictionary(g => g.Id);
            var goalDtos = sprintGoals.Select(g => new SprintGoalDto(g.Id, g.Title, g.Unit, g.TargetAmount,
                g.Description, g.SortOrder, Math.Round(g.Logs.Sum(l => l.Amount), 2))).ToList();

            // Include SprintGoal in CustomGoals — need to load them with the FK
            var goalsWithSg = await db.WeekPlanGoals.AsNoTracking()
                .Where(g => g.WeekPlanId == plan.Id).OrderBy(g => g.SortOrder).ToListAsync();
            var weekGoalDtos = goalsWithSg.Select(g => {
                SprintGoal? sg = g.SprintGoalId.HasValue && sgLookup.TryGetValue(g.SprintGoalId.Value, out var s) ? s : null;
                return new WeekPlanGoalDto(g.Id, g.Title, g.TargetDescription, g.TargetAmount, g.ResultAmount, g.ResultNote, g.IsCompleted, g.SortOrder,
                    g.SprintGoalId, sg?.Title, sg?.TargetAmount, sg != null ? Math.Round(sg.Logs.Sum(l => l.Amount), 2) : null, sg?.Unit);
            }).ToList();

            return Results.Ok(new WeekPlanDto(plan.Id, plan.RoadmapId, monday.ToString("yyyy-MM-dd"), plan.IsClosed, plan.Notes,
                scheduledItems, weekGoalDtos,
                ctDtos, clDtos, ToSprintDto(sprint), goalDtos,
                await SprintExperiences.WeekAsync(db, sprint, monday),
                await SprintNetwork.WeekAsync(db, sprint, monday)));
        });

        weeks.MapPost("/{date}/goals", async (Guid roadmapId, string date, CreateWeekPlanGoalRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var dow = ((int)pd.DayOfWeek + 6) % 7; var monday = pd.AddDays(-dow);
            var plan = await db.WeekPlans.Include(w => w.CustomGoals).FirstOrDefaultAsync(w => w.RoadmapId == roadmapId && w.WeekStart == monday);
            if (plan is null) { plan = new WeekPlan { Id = Guid.NewGuid(), RoadmapId = roadmapId, WeekStart = monday }; db.WeekPlans.Add(plan); await db.SaveChangesAsync(); }
            var maxSort = plan.CustomGoals.Any() ? plan.CustomGoals.Max(g => g.SortOrder) : -1;
            var goal = new WeekPlanGoal { Id = Guid.NewGuid(), WeekPlanId = plan.Id, Title = req.Title, TargetDescription = req.TargetDescription, TargetAmount = req.TargetAmount, SprintGoalId = req.SprintGoalId, SortOrder = maxSort + 1 };
            db.WeekPlanGoals.Add(goal); await db.SaveChangesAsync();
            return Results.Created("", new WeekPlanGoalDto(goal.Id, goal.Title, goal.TargetDescription, goal.TargetAmount, goal.ResultAmount, goal.ResultNote, goal.IsCompleted, goal.SortOrder,
                goal.SprintGoalId, null, null, null, null));
        });

        weeks.MapPut("/{date}/goals/{goalId:guid}", async (Guid roadmapId, string date, Guid goalId, UpdateWeekPlanGoalRequest req, RoadmapDbContext db) =>
        {
            var goal = await db.WeekPlanGoals.Include(g => g.WeekPlan).FirstOrDefaultAsync(g => g.Id == goalId && g.WeekPlan.RoadmapId == roadmapId);
            if (goal is null) return Results.NotFound();
            goal.Title = req.Title; goal.TargetDescription = req.TargetDescription; goal.TargetAmount = req.TargetAmount;
            goal.ResultAmount = req.ResultAmount; goal.ResultNote = req.ResultNote; goal.IsCompleted = req.IsCompleted;

            // When marking complete on a linked goal, auto-set ResultAmount
            if (goal.SprintGoalId.HasValue && req.IsCompleted && !req.ResultAmount.HasValue)
            {
                if (goal.TargetAmount.HasValue && goal.TargetAmount.Value > 0)
                    goal.ResultAmount = goal.TargetAmount;
                else
                {
                    // Fall back to sprint goal's target or 1
                    var sg = await db.SprintGoals.AsNoTracking().FirstOrDefaultAsync(g => g.Id == goal.SprintGoalId.Value);
                    goal.ResultAmount = sg?.TargetAmount > 0 ? sg.TargetAmount : 1;
                }
            }

            // When explicitly uncompleting (resultAmount sent as null), clear the log
            if (goal.SprintGoalId.HasValue && !req.IsCompleted && !req.ResultAmount.HasValue)
            {
                goal.ResultAmount = null;
            }

            // Sync to sprint goal log if linked
            if (goal.SprintGoalId.HasValue)
            {
                var weekDate = goal.WeekPlan.WeekStart;
                var existing = await db.SprintGoalLogs.FirstOrDefaultAsync(l =>
                    l.SprintGoalId == goal.SprintGoalId.Value && l.Date == weekDate);
                var syncAmount = goal.ResultAmount ?? 0;

                if (existing != null)
                {
                    if (syncAmount > 0) existing.Amount = syncAmount;
                    else db.SprintGoalLogs.Remove(existing);
                }
                else if (syncAmount > 0)
                {
                    db.SprintGoalLogs.Add(new SprintGoalLog
                    {
                        Id = Guid.NewGuid(), SprintGoalId = goal.SprintGoalId.Value,
                        Date = weekDate, Amount = syncAmount
                    });
                }
            }

            await db.SaveChangesAsync(); return Results.NoContent();
        });

        weeks.MapDelete("/{date}/goals/{goalId:guid}", async (Guid roadmapId, string date, Guid goalId, RoadmapDbContext db) =>
        {
            var goal = await db.WeekPlanGoals.Include(g => g.WeekPlan).FirstOrDefaultAsync(g => g.Id == goalId && g.WeekPlan.RoadmapId == roadmapId);
            if (goal is null) return Results.NotFound(); db.WeekPlanGoals.Remove(goal); await db.SaveChangesAsync(); return Results.NoContent();
        });

        weeks.MapPatch("/{date}/close", async (Guid roadmapId, string date, CloseWeekPlanRequest? req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var dow = ((int)pd.DayOfWeek + 6) % 7; var monday = pd.AddDays(-dow);
            var plan = await db.WeekPlans.FirstOrDefaultAsync(w => w.RoadmapId == roadmapId && w.WeekStart == monday);
            if (plan is null) return Results.NotFound();
            plan.IsClosed = !plan.IsClosed; if (req?.Notes != null) plan.Notes = req.Notes;
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // ===== Relax Days =====
        app.MapPost("/api/roadmaps/{roadmapId:guid}/relaxdays/{date}", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var existing = await db.RelaxDays.FirstOrDefaultAsync(r => r.RoadmapId == roadmapId && r.Date == pd);
            if (existing != null) { db.RelaxDays.Remove(existing); await db.SaveChangesAsync(); return Results.Ok(new { isRelaxDay = false }); }
            db.RelaxDays.Add(new RelaxDay { Id = Guid.NewGuid(), RoadmapId = roadmapId, Date = pd });
            await db.SaveChangesAsync(); return Results.Ok(new { isRelaxDay = true });
        });

        // ===== Schedule Blocks =====
        var sblocks = app.MapGroup("/api/roadmaps/{roadmapId:guid}/blocks").WithTags("ScheduleBlocks");

        sblocks.MapGet("/", async (Guid roadmapId, RoadmapDbContext db) =>
        {
            var blocks = await db.ScheduleBlocks.AsNoTracking().Include(sb => sb.Items.OrderBy(i => i.BlockSortOrder))
                .Where(sb => sb.RoadmapId == roadmapId).OrderBy(sb => sb.SortOrder).ToListAsync();
            return Results.Ok(blocks.Select(sb => new ScheduleBlockDefDto(sb.Id, sb.Name, sb.ScheduleTemplate, sb.SortOrder, sb.Mode.ToString(),
                sb.Items.Select(i => new ScheduleBlockItemDto(i.Id, i.Title, i.Unit, i.TotalSize, i.UnitsPerHour, i.Status.ToString(), i.BlockSortOrder, i.IsActiveInBlock)).ToList())).ToList());
        });

        sblocks.MapPost("/", async (Guid roadmapId, CreateScheduleBlockRequest req, RoadmapDbContext db) =>
        {
            var maxSort = await db.ScheduleBlocks.Where(sb => sb.RoadmapId == roadmapId).MaxAsync(sb => (int?)sb.SortOrder) ?? -1;
            var sb = new ScheduleBlock { Id = Guid.NewGuid(), RoadmapId = roadmapId, Name = req.Name.Trim(),
                ScheduleTemplate = req.ScheduleTemplate, SortOrder = maxSort + 1, Mode = ParseBlockMode(req.Mode) };
            db.ScheduleBlocks.Add(sb); await db.SaveChangesAsync();
            return Results.Created("", new ScheduleBlockDefDto(sb.Id, sb.Name, sb.ScheduleTemplate, sb.SortOrder, sb.Mode.ToString(), []));
        });

        sblocks.MapPut("/{blockId:guid}", async (Guid roadmapId, Guid blockId, UpdateScheduleBlockRequest req, RoadmapDbContext db) =>
        {
            var sb = await db.ScheduleBlocks.FirstOrDefaultAsync(x => x.Id == blockId && x.RoadmapId == roadmapId);
            if (sb is null) return Results.NotFound();
            sb.Name = req.Name.Trim(); sb.ScheduleTemplate = req.ScheduleTemplate;
            // Omitting mode leaves it alone, so callers that predate pools can't reset a block.
            if (req.Mode is not null) sb.Mode = ParseBlockMode(req.Mode);
            await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        // Which items are in play in a pool block. The request carries the whole active set, so
        // the checkbox list saves as one call and anything left out goes inactive.
        sblocks.MapPut("/{blockId:guid}/items/active", async (Guid roadmapId, Guid blockId, SetBlockItemsActiveRequest req, RoadmapDbContext db) =>
        {
            var sb = await db.ScheduleBlocks.FirstOrDefaultAsync(x => x.Id == blockId && x.RoadmapId == roadmapId);
            if (sb is null) return Results.NotFound();
            var active = new HashSet<Guid>(req.ActiveNodeIds);
            var items = await db.Nodes.Where(n => n.ScheduleBlockId == blockId).ToListAsync();
            foreach (var i in items) i.IsActiveInBlock = active.Contains(i.Id);
            await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        sblocks.MapDelete("/{blockId:guid}", async (Guid roadmapId, Guid blockId, RoadmapDbContext db) =>
        {
            var sb = await db.ScheduleBlocks.FirstOrDefaultAsync(x => x.Id == blockId && x.RoadmapId == roadmapId);
            if (sb is null) return Results.NotFound();
            // Unlink items (set ScheduleBlockId to null)
            var items = await db.Nodes.Where(n => n.ScheduleBlockId == blockId).ToListAsync();
            foreach (var i in items) { i.ScheduleBlockId = null; i.BlockSortOrder = 0; }
            db.ScheduleBlocks.Remove(sb); await db.SaveChangesAsync();
            await ReplanStartedSprintsAsync(db, roadmapId);
            return Results.NoContent();
        });

        // Assign item to block (appended to its order; moves it out of any other block)
        sblocks.MapPost("/{blockId:guid}/items", async (Guid roadmapId, Guid blockId, AssignToBlockRequest req, RoadmapDbContext db) =>
            BlockResult(await ScheduleBlockLogic.AssignAsync(db, roadmapId, blockId, req.NodeId, position: null)));

        // Remove item from block
        sblocks.MapDelete("/{blockId:guid}/items/{nodeId:guid}", async (Guid roadmapId, Guid blockId, Guid nodeId, RoadmapDbContext db) =>
            BlockResult(await ScheduleBlockLogic.RemoveAsync(db, roadmapId, nodeId, blockId)));

        // Reorder item within block
        sblocks.MapPatch("/{blockId:guid}/items/{nodeId:guid}/reorder", async (Guid roadmapId, Guid blockId, Guid nodeId, ReorderNodeRequest req, RoadmapDbContext db) =>
        {
            var ids = await db.Nodes.Where(n => n.ScheduleBlockId == blockId)
                .OrderBy(n => n.BlockSortOrder).ThenBy(n => n.SortOrder).Select(n => n.Id).ToListAsync();
            var idx = ids.IndexOf(nodeId);
            if (idx < 0) return Results.NotFound();
            var newIdx = req.Direction == "up" ? idx - 1 : idx + 1;
            if (newIdx < 0 || newIdx >= ids.Count) return Results.BadRequest("Already at edge.");
            (ids[idx], ids[newIdx]) = (ids[newIdx], ids[idx]);
            return BlockResult(await ScheduleBlockLogic.ReorderAsync(db, roadmapId, blockId, ids));
        });

        // Batch reorder — set full order from an array of node IDs
        sblocks.MapPut("/{blockId:guid}/items/reorder", async (Guid roadmapId, Guid blockId, BatchReorderRequest req, RoadmapDbContext db) =>
            BlockResult(await ScheduleBlockLogic.ReorderAsync(db, roadmapId, blockId, req.NodeIds)));

        // ===== Custom Logs =====
        var clogs = app.MapGroup("/api/roadmaps/{roadmapId:guid}/customlogs").WithTags("CustomLogs");

        clogs.MapGet("/", async (Guid roadmapId, RoadmapDbContext db) =>
            Results.Ok(await db.CustomLogs.AsNoTracking().Where(c => c.RoadmapId == roadmapId)
                .OrderByDescending(c => c.Date).ThenByDescending(c => c.CreatedAt)
                .Select(c => new CustomLogDto(c.Id, c.Title, c.Points, c.Date.ToString("yyyy-MM-dd"), c.Note)).ToListAsync()));

        clogs.MapPost("/", async (Guid roadmapId, CreateCustomLogRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(req.Date, out var pd)) return Results.BadRequest("Invalid date.");
            var c = new CustomLog { Id = Guid.NewGuid(), RoadmapId = roadmapId, Title = req.Title.Trim(), Points = req.Points, Date = pd, Note = req.Note };
            db.CustomLogs.Add(c); await db.SaveChangesAsync();
            return Results.Created("", new CustomLogDto(c.Id, c.Title, c.Points, c.Date.ToString("yyyy-MM-dd"), c.Note));
        });

        clogs.MapDelete("/{logId:guid}", async (Guid roadmapId, Guid logId, RoadmapDbContext db) =>
        {
            var c = await db.CustomLogs.FirstOrDefaultAsync(x => x.Id == logId && x.RoadmapId == roadmapId);
            if (c is null) return Results.NotFound(); db.CustomLogs.Remove(c); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Subpoints for a checklist node on a given date — templates + per-day check state
        app.MapGet("/api/roadmaps/{roadmapId:guid}/schedule/{date}/subpoints/{nodeId:guid}", async (Guid roadmapId, string date, Guid nodeId, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            if (!await db.Nodes.AnyAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId)) return Results.NotFound();
            var sps = await db.NodeSubPoints.AsNoTracking().Where(s => s.NodeId == nodeId).OrderBy(s => s.SortOrder).ToListAsync();
            var checkedIds = await db.NodeSubPointChecks.AsNoTracking()
                .Where(c => c.Date == pd && sps.Select(s => s.Id).Contains(c.SubPointId))
                .Select(c => c.SubPointId).ToListAsync();
            var checkedSet = new HashSet<Guid>(checkedIds);
            return Results.Ok(sps.Select(s => new ScheduleSubPointDto(s.Id, s.Title, s.SortOrder, checkedSet.Contains(s.Id))));
        });

        // Toggle a subpoint's check state for a date. Auto-creates a WorkLog of 1 unit when all become checked.
        app.MapPatch("/api/roadmaps/{roadmapId:guid}/schedule/{date}/subpoints/{nodeId:guid}/{spId:guid}", async (Guid roadmapId, string date, Guid nodeId, Guid spId, ToggleNodeSubPointRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId && n.RoadmapId == roadmapId);
            if (node is null) return Results.NotFound();
            var sp = await db.NodeSubPoints.FirstOrDefaultAsync(s => s.Id == spId && s.NodeId == nodeId);
            if (sp is null) return Results.NotFound();

            var existing = await db.NodeSubPointChecks.FirstOrDefaultAsync(c => c.SubPointId == spId && c.Date == pd);
            if (req.IsChecked && existing is null)
                db.NodeSubPointChecks.Add(new NodeSubPointCheck { Id = Guid.NewGuid(), SubPointId = spId, Date = pd });
            else if (!req.IsChecked && existing != null)
                db.NodeSubPointChecks.Remove(existing);
            await db.SaveChangesAsync();

            // After toggling: if every subpoint for this node has a check for this date, auto-log 1 unit (if not already logged).
            var allSpIds = await db.NodeSubPoints.Where(s => s.NodeId == nodeId).Select(s => s.Id).ToListAsync();
            if (allSpIds.Count > 0)
            {
                var checkedCount = await db.NodeSubPointChecks.CountAsync(c => allSpIds.Contains(c.SubPointId) && c.Date == pd);
                if (checkedCount == allSpIds.Count)
                {
                    var sprint = await db.Sprints.FirstOrDefaultAsync(s => s.RoadmapId == roadmapId && s.StartDate <= pd && s.EndDate >= pd && s.IsStarted);
                    if (sprint != null)
                    {
                        var existingLog = await db.WorkLogs.FirstOrDefaultAsync(w => w.SprintId == sprint.Id && w.NodeId == nodeId && w.Date == pd);
                        if (existingLog is null)
                        {
                            db.WorkLogs.Add(new WorkLog { Id = Guid.NewGuid(), RoadmapId = roadmapId, SprintId = sprint.Id,
                                NodeId = nodeId, Date = pd, Amount = 1, Note = "via subpoints" });
                            await db.SaveChangesAsync();
                            if (node.TotalSize.HasValue && node.Status != ActionItemStatus.Completed)
                            {
                                var totalLogged = await db.WorkLogs.Where(w => w.NodeId == nodeId).SumAsync(w => w.Amount);
                                if (totalLogged >= node.TotalSize.Value)
                                {
                                    var oldStatus = node.Status;
                                    node.Status = ActionItemStatus.Completed;
                                    db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = roadmapId, NodeId = nodeId, OldStatus = oldStatus, NewStatus = ActionItemStatus.Completed, Trigger = "auto_completed" });
                                    await ActivateNextInQueue(db, node);
                                    await db.SaveChangesAsync();
                                }
                            }
                        }
                    }
                }
            }
            return Results.NoContent();
        });

        // Get custom logs for a specific date (schedule sidebar)
        app.MapGet("/api/roadmaps/{roadmapId:guid}/schedule/{date}/customlogs", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            return Results.Ok(await db.CustomLogs.AsNoTracking().Where(c => c.RoadmapId == roadmapId && c.Date == pd)
                .OrderBy(c => c.CreatedAt)
                .Select(c => new CustomLogDto(c.Id, c.Title, c.Points, c.Date.ToString("yyyy-MM-dd"), c.Note)).ToListAsync());
        });

        // ===== Single Tasks =====
        // The rules — projects, dependencies, what "blocked" means, ordering — live in TaskLogic,
        // shared with the MCP tools so the two surfaces cannot drift.
        var tasks = app.MapGroup("/api/roadmaps/{roadmapId:guid}/tasks").WithTags("Tasks");

        tasks.MapGet("/", async (Guid roadmapId, Guid? projectId, bool? completed, RoadmapDbContext db) =>
            Results.Ok((await TaskLogic.LoadAsync(db, roadmapId, projectId, completed)).Select(TaskLogic.ToDto).ToList()));

        tasks.MapGet("/{taskId:guid}", async (Guid roadmapId, Guid taskId, RoadmapDbContext db) =>
        {
            var t = await TaskLogic.LoadOneAsync(db, roadmapId, taskId);
            return t is null ? Results.NotFound() : Results.Ok(TaskLogic.ToDto(t));
        });

        tasks.MapPost("/", async (Guid roadmapId, CreateSingleTaskRequest req, RoadmapDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Title)) return Results.BadRequest("Title is required.");
            if (!DateOnly.TryParse(req.StartDate, out var sd)) return Results.BadRequest("Invalid start date.");
            DateOnly? dd = null;
            if (!string.IsNullOrWhiteSpace(req.DueDate))
            {
                if (!DateOnly.TryParse(req.DueDate, out var parsed)) return Results.BadRequest("Invalid due date.");
                dd = parsed;
            }
            if (!TaskLogic.TryParsePriority(req.Priority, out var pri)) return Results.BadRequest(TaskLogic.PriorityHelp);
            if (!TaskLogic.TryParseWeekdays(req.Weekdays, out var weekdays)) return Results.BadRequest(TaskLogic.WeekdaysHelp);
            if (!(req.EstimatedHours > 0)) return Results.BadRequest("Estimated hours must be positive.");
            var proj = await TaskLogic.ResolveProjectAsync(db, roadmapId, req.ProjectId, null);
            if (proj.Error is not null) return Results.BadRequest(proj.Error);
            var t = new SingleTask { Id = Guid.NewGuid(), RoadmapId = roadmapId, Title = req.Title.Trim(),
                Priority = pri, EstimatedHours = req.EstimatedHours, Weekdays = weekdays,
                StartDate = sd, DueDate = dd, ProjectId = proj.Project?.Id };
            db.SingleTasks.Add(t);
            var depError = await TaskLogic.SetDependenciesAsync(db, roadmapId, t.Id, req.DependsOnIds ?? []);
            if (depError is not null) return Results.BadRequest(depError);
            await db.SaveChangesAsync();
            return Results.Created($"/api/roadmaps/{roadmapId}/tasks/{t.Id}", TaskLogic.ToDto((await TaskLogic.LoadOneAsync(db, roadmapId, t.Id))!));
        });

        tasks.MapPut("/{taskId:guid}", async (Guid roadmapId, Guid taskId, UpdateSingleTaskRequest req, RoadmapDbContext db) =>
        {
            var t = await db.SingleTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.RoadmapId == roadmapId);
            if (t is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(req.Title)) return Results.BadRequest("Title is required.");
            if (!DateOnly.TryParse(req.StartDate, out var sd)) return Results.BadRequest("Invalid start date.");
            DateOnly? dd = null;
            if (!string.IsNullOrWhiteSpace(req.DueDate))
            {
                if (!DateOnly.TryParse(req.DueDate, out var parsed)) return Results.BadRequest("Invalid due date.");
                dd = parsed;
            }
            if (!TaskLogic.TryParsePriority(req.Priority, out var pri)) return Results.BadRequest(TaskLogic.PriorityHelp);
            if (!TaskLogic.TryParseWeekdays(req.Weekdays, out var weekdays)) return Results.BadRequest(TaskLogic.WeekdaysHelp);
            if (!(req.EstimatedHours > 0)) return Results.BadRequest("Estimated hours must be positive.");
            var proj = await TaskLogic.ResolveProjectAsync(db, roadmapId, req.ProjectId, null);
            if (proj.Error is not null) return Results.BadRequest(proj.Error);
            t.Title = req.Title.Trim(); t.Priority = pri; t.EstimatedHours = req.EstimatedHours; t.Weekdays = weekdays;
            t.StartDate = sd; t.DueDate = dd; t.ProjectId = proj.Project?.Id;
            if (req.DependsOnIds is not null)
            {
                var depError = await TaskLogic.SetDependenciesAsync(db, roadmapId, t.Id, req.DependsOnIds);
                if (depError is not null) return Results.BadRequest(depError);
            }
            await db.SaveChangesAsync();
            return Results.Ok(TaskLogic.ToDto((await TaskLogic.LoadOneAsync(db, roadmapId, t.Id))!));
        });

        // The prerequisites as a whole: the list given replaces what was there, [] clears.
        tasks.MapPut("/{taskId:guid}/dependencies", async (Guid roadmapId, Guid taskId, SetTaskDependenciesRequest req, RoadmapDbContext db) =>
        {
            if (!await db.SingleTasks.AnyAsync(x => x.Id == taskId && x.RoadmapId == roadmapId)) return Results.NotFound();
            var error = await TaskLogic.SetDependenciesAsync(db, roadmapId, taskId, req.DependsOnIds ?? []);
            if (error is not null) return Results.BadRequest(error);
            await db.SaveChangesAsync();
            return Results.Ok(TaskLogic.ToDto((await TaskLogic.LoadOneAsync(db, roadmapId, taskId))!));
        });

        tasks.MapDelete("/{taskId:guid}", async (Guid roadmapId, Guid taskId, RoadmapDbContext db) =>
        {
            var t = await db.SingleTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.RoadmapId == roadmapId);
            if (t is null) return Results.NotFound(); db.SingleTasks.Remove(t); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Complete a task (credits points to the given date). Allowed while blocked — the
        // dependency is advice about order, not a lock — the tab asks before doing it.
        tasks.MapPatch("/{taskId:guid}/complete", async (Guid roadmapId, Guid taskId, CompleteTaskRequest req, RoadmapDbContext db) =>
        {
            var t = await db.SingleTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.RoadmapId == roadmapId);
            if (t is null) return Results.NotFound();
            if (!DateOnly.TryParse(req.Date, out var cd)) return Results.BadRequest("Invalid date.");
            t.IsCompleted = true; t.CompletedDate = cd;
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Uncomplete a task
        tasks.MapPatch("/{taskId:guid}/uncomplete", async (Guid roadmapId, Guid taskId, RoadmapDbContext db) =>
        {
            var t = await db.SingleTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.RoadmapId == roadmapId);
            if (t is null) return Results.NotFound();
            t.IsCompleted = false; t.CompletedDate = null;
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Delay a task by 3 days from today
        tasks.MapPatch("/{taskId:guid}/delay", async (Guid roadmapId, Guid taskId, RoadmapDbContext db) =>
        {
            var t = await db.SingleTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.RoadmapId == roadmapId);
            if (t is null) return Results.NotFound();
            t.DelayedUntil = AppClock.Today().AddDays(3);
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Get tasks selected for a specific date (schedule view)
        app.MapGet("/api/roadmaps/{roadmapId:guid}/schedule/{date}/tasks", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var dow = (int)pd.DayOfWeek;
            var today = AppClock.Today();

            // Ordered in memory so High comes before Medium before Low (the column holds the name).
            var candidates = (await db.SingleTasks.AsNoTracking()
                .Where(t => t.RoadmapId == roadmapId && !t.IsCompleted && t.StartDate <= pd
                    && (t.DelayedUntil == null || t.DelayedUntil <= pd))
                .Include(t => t.Project)
                .Include(t => t.DependsOn).ThenInclude(d => d.DependsOnTask)
                .ToListAsync())
                // A blocked task is not doable today, whatever its priority: it waits for its prerequisites.
                .Where(t => !TaskLogic.IsBlocked(t))
                .OrderBy(t => t.Priority).ThenBy(t => t.CreatedAt).ToList();

            // Also include tasks completed on this specific date
            var completedToday = await db.SingleTasks.AsNoTracking()
                .Where(t => t.RoadmapId == roadmapId && t.IsCompleted && t.CompletedDate == pd)
                .Include(t => t.Project).ToListAsync();

            // Filter by weekday
            var eligible = candidates.Where(t => {
                if (string.IsNullOrEmpty(t.Weekdays)) return true;
                try { var days = System.Text.Json.JsonSerializer.Deserialize<int[]>(t.Weekdays); return days?.Contains(dow) ?? true; }
                catch { return true; }
            }).ToList();

            // Select tasks fitting within 3hr cap
            var selected = new List<SingleTask>();
            double totalHours = 0;
            foreach (var t in eligible)
            {
                if (totalHours + t.EstimatedHours <= 3 || selected.Count == 0)
                {
                    selected.Add(t);
                    totalHours += t.EstimatedHours;
                    if (totalHours >= 3) break;
                }
            }

            // Merge with completed-today tasks (avoid duplicates)
            var selectedIds = selected.Select(s => s.Id).ToHashSet();
            foreach (var ct in completedToday.Where(ct => !selectedIds.Contains(ct.Id)))
                selected.Add(ct);

            // The week's Network people (the user's call, 2026-12-31): a person is met some time in
            // their week, not on a day of it, so everyone whose due date falls in this day's
            // Monday–Sunday week is shown on each of its seven days — outside the 3-hour pick and
            // whatever their priority or start date; a met one stays, ticked. A delay still hides one.
            var weekStart = SprintExperiences.MondayOf(pd);
            var weekEnd = weekStart.AddDays(6);
            var network = await TaskLogic.FindProjectByNameAsync(db, roadmapId, SprintNetwork.ProjectName);
            var networkId = network?.Id ?? Guid.Empty; // no Network project → nothing matches
            if (network is not null)
            {
                var people = await db.SingleTasks.AsNoTracking()
                    .Where(t => t.RoadmapId == roadmapId && t.ProjectId == networkId
                        && t.DueDate != null && t.DueDate >= weekStart && t.DueDate <= weekEnd
                        && (t.IsCompleted || t.DelayedUntil == null || t.DelayedUntil <= pd))
                    .Include(t => t.Project)
                    .OrderBy(t => t.DueDate).ThenBy(t => t.CreatedAt)
                    .ToListAsync();
                var shownIds = selected.Select(s => s.Id).ToHashSet();
                selected.AddRange(people.Where(person => !shownIds.Contains(person.Id)));
            }

            // Overdue = the due date has passed; a Network person's due date stands for its whole
            // week, so that one is overdue only once the week is over.
            Func<SingleTask, bool> overdue = t => !t.IsCompleted && t.DueDate.HasValue
                && (t.ProjectId == networkId ? SprintExperiences.MondayOf(t.DueDate.Value).AddDays(6) : t.DueDate.Value) < today;

            return Results.Ok(selected.Select(t => new ScheduleTaskDto(t.Id, t.Title, t.Priority.ToString(),
                t.EstimatedHours, TaskLogic.Points(t),
                t.IsCompleted, t.DueDate?.ToString("yyyy-MM-dd"),
                overdue(t),
                TaskLogic.Ref(t.Project))).ToList());
        });

        // ===== Task projects =====
        var taskProjects = app.MapGroup("/api/roadmaps/{roadmapId:guid}/task-projects").WithTags("TaskProjects");

        taskProjects.MapGet("/", async (Guid roadmapId, RoadmapDbContext db) =>
            Results.Ok(await TaskLogic.LoadProjectsAsync(db, roadmapId)));

        taskProjects.MapPost("/", async (Guid roadmapId, CreateTaskProjectRequest req, RoadmapDbContext db) =>
        {
            var name = TaskLogic.CleanProjectName(req.Name);
            if (name is null) return Results.BadRequest("Name is required.");
            if (!TaskLogic.TryParseColor(req.Color, out var color)) return Results.BadRequest(TaskLogic.ColorHelp);
            if (await TaskLogic.FindProjectByNameAsync(db, roadmapId, name) is not null)
                return Results.Conflict($"A project named \"{name}\" already exists.");
            var p = await TaskLogic.NewProjectAsync(db, roadmapId, name, color);
            await db.SaveChangesAsync();
            return Results.Created($"/api/roadmaps/{roadmapId}/task-projects/{p.Id}", TaskLogic.ToDto(p, []));
        });

        taskProjects.MapPut("/{projectId:guid}", async (Guid roadmapId, Guid projectId, UpdateTaskProjectRequest req, RoadmapDbContext db) =>
        {
            var p = await db.TaskProjects.FirstOrDefaultAsync(x => x.Id == projectId && x.RoadmapId == roadmapId);
            if (p is null) return Results.NotFound();
            var name = TaskLogic.CleanProjectName(req.Name);
            if (name is null) return Results.BadRequest("Name is required.");
            if (!TaskLogic.TryParseColor(req.Color, out var color)) return Results.BadRequest(TaskLogic.ColorHelp);
            var clash = await TaskLogic.FindProjectByNameAsync(db, roadmapId, name);
            if (clash is not null && clash.Id != p.Id) return Results.Conflict($"A project named \"{name}\" already exists.");
            p.Name = name;
            if (color is not null) p.Color = color;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // Tasks keep existing, unassigned (FK ON DELETE SET NULL).
        taskProjects.MapDelete("/{projectId:guid}", async (Guid roadmapId, Guid projectId, RoadmapDbContext db) =>
        {
            var p = await db.TaskProjects.FirstOrDefaultAsync(x => x.Id == projectId && x.RoadmapId == roadmapId);
            if (p is null) return Results.NotFound();
            db.TaskProjects.Remove(p); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // ===== Habits =====
        var habits = app.MapGroup("/api/roadmaps/{roadmapId:guid}/habits").WithTags("Habits");

        // Global habit library
        habits.MapGet("/", async (Guid roadmapId, RoadmapDbContext db) =>
            Results.Ok(await db.Habits.AsNoTracking().Where(h => h.RoadmapId == roadmapId).OrderBy(h => h.CreatedAt)
                .Select(h => new HabitDto(h.Id, h.Name, h.CreatedAt)).ToListAsync()));

        habits.MapPost("/", async (Guid roadmapId, CreateHabitRequest req, RoadmapDbContext db) =>
        {
            var h = new Habit { Id = Guid.NewGuid(), RoadmapId = roadmapId, Name = req.Name.Trim() };
            db.Habits.Add(h); await db.SaveChangesAsync();
            return Results.Created("", new HabitDto(h.Id, h.Name, h.CreatedAt));
        });

        habits.MapDelete("/{habitId:guid}", async (Guid roadmapId, Guid habitId, RoadmapDbContext db) =>
        {
            var h = await db.Habits.FirstOrDefaultAsync(x => x.Id == habitId && x.RoadmapId == roadmapId);
            if (h is null) return Results.NotFound(); db.Habits.Remove(h); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Sprint-habit links
        var sprintHabits = app.MapGroup("/api/roadmaps/{roadmapId:guid}/sprints/{sprintId:guid}/habits").WithTags("SprintHabits");

        sprintHabits.MapGet("/", async (Guid roadmapId, Guid sprintId, RoadmapDbContext db) =>
        {
            var sprint = await db.Sprints.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sprintId && s.RoadmapId == roadmapId);
            if (sprint is null) return Results.NotFound();
            var shs = await db.SprintHabits.AsNoTracking().Include(sh => sh.Habit).Include(sh => sh.Checks)
                .Where(sh => sh.SprintId == sprintId).ToListAsync();
            var dates = new List<DateOnly>();
            for (var d = sprint.StartDate; d <= sprint.EndDate; d = d.AddDays(1)) dates.Add(d);
            return Results.Ok(shs.Select(sh => BuildSprintHabitDto(sh, dates)).ToList());
        });

        sprintHabits.MapPost("/", async (Guid roadmapId, Guid sprintId, AddSprintHabitRequest req, RoadmapDbContext db) =>
        {
            if (!await db.Habits.AnyAsync(h => h.Id == req.HabitId && h.RoadmapId == roadmapId)) return Results.NotFound();
            var existing = await db.SprintHabits.FirstOrDefaultAsync(sh => sh.SprintId == sprintId && sh.HabitId == req.HabitId);
            if (existing != null)
            {
                // If paused, resume it
                if (existing.IsPaused) { existing.IsPaused = false; await db.SaveChangesAsync(); return Results.Ok(existing.Id); }
                return Results.Conflict("Already tracked");
            }
            var sh = new SprintHabit { Id = Guid.NewGuid(), SprintId = sprintId, HabitId = req.HabitId };
            db.SprintHabits.Add(sh); await db.SaveChangesAsync();
            return Results.Created("", sh.Id);
        });

        // Pause (untrack) — keeps the record, zeroes checks, hides from schedule
        sprintHabits.MapPatch("/{sprintHabitId:guid}/pause", async (Guid roadmapId, Guid sprintId, Guid sprintHabitId, RoadmapDbContext db) =>
        {
            var sh = await db.SprintHabits.Include(x => x.Checks).FirstOrDefaultAsync(x => x.Id == sprintHabitId && x.SprintId == sprintId);
            if (sh is null) return Results.NotFound();
            sh.IsPaused = true;
            db.HabitChecks.RemoveRange(sh.Checks); // zero the tracked results
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Resume a paused habit
        sprintHabits.MapPatch("/{sprintHabitId:guid}/resume", async (Guid roadmapId, Guid sprintId, Guid sprintHabitId, RoadmapDbContext db) =>
        {
            var sh = await db.SprintHabits.FirstOrDefaultAsync(x => x.Id == sprintHabitId && x.SprintId == sprintId);
            if (sh is null) return Results.NotFound();
            sh.IsPaused = false;
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Delete entirely (permanent removal)
        sprintHabits.MapDelete("/{sprintHabitId:guid}", async (Guid roadmapId, Guid sprintId, Guid sprintHabitId, RoadmapDbContext db) =>
        {
            var sh = await db.SprintHabits.FirstOrDefaultAsync(x => x.Id == sprintHabitId && x.SprintId == sprintId);
            if (sh is null) return Results.NotFound(); db.SprintHabits.Remove(sh); await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Toggle habit check for a date
        sprintHabits.MapPut("/{sprintHabitId:guid}/check", async (Guid roadmapId, Guid sprintId, Guid sprintHabitId, ToggleHabitCheckRequest req, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(req.Date, out var pd)) return Results.BadRequest("Invalid date.");
            var sh = await db.SprintHabits.FirstOrDefaultAsync(x => x.Id == sprintHabitId && x.SprintId == sprintId);
            if (sh is null) return Results.NotFound();
            var ex = await db.HabitChecks.FirstOrDefaultAsync(c => c.SprintHabitId == sprintHabitId && c.Date == pd);
            if (ex != null) { ex.IsChecked = req.IsChecked; }
            else db.HabitChecks.Add(new HabitCheck { Id = Guid.NewGuid(), SprintHabitId = sprintHabitId, Date = pd, IsChecked = req.IsChecked });
            await db.SaveChangesAsync(); return Results.NoContent();
        });

        // Schedule-page view: habits for a specific date
        app.MapGet("/api/roadmaps/{roadmapId:guid}/schedule/{date}/habits", async (Guid roadmapId, string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var pd)) return Results.BadRequest("Invalid date.");
            var sprint = await db.Sprints.AsNoTracking().FirstOrDefaultAsync(s => s.RoadmapId == roadmapId && s.StartDate <= pd && s.EndDate >= pd);
            if (sprint is null) return Results.Ok(new List<ScheduleHabitDto>());
            var shs = await db.SprintHabits.AsNoTracking().Include(sh => sh.Habit).Include(sh => sh.Checks)
                .Where(sh => sh.SprintId == sprint.Id && !sh.IsPaused).ToListAsync();
            var dates = new List<DateOnly>();
            for (var d = sprint.StartDate; d <= pd; d = d.AddDays(1)) dates.Add(d);
            return Results.Ok(shs.Select(sh =>
            {
                var todayCheck = sh.Checks.FirstOrDefault(c => c.Date == pd);
                var (current, _, formed) = ComputeStreak(sh.Checks, dates);
                return new ScheduleHabitDto(sh.Id, sh.HabitId, sh.Habit.Name, todayCheck?.IsChecked ?? false, current, formed);
            }).ToList());
        });

        // ===== Job scouting (global — postings imported from the Finder pipeline) =====
        // Imports happen through the MCP tools, which is how the scout feeds in; what lives here
        // is reading a day, the per-posting CV and application writes, and deleting a day.
        var jobs = app.MapGroup("/api/job-runs").WithTags("JobRuns").RequireAuthorization();

        // Day list for the tab's date picker — no posting bodies, just the summaries.
        jobs.MapGet("/", async (RoadmapDbContext db) =>
        {
            var list = await db.JobRuns.AsNoTracking()
                .OrderByDescending(r => r.RunDate)
                .Select(r => new JobRunSummaryDto(r.Id, r.RunDate.ToString("yyyy-MM-dd"), r.Queries,
                    r.MaxAgeDays, r.RawCount, r.Postings.Count, r.CreatedAt))
                .ToListAsync();
            return Results.Ok(list);
        });

        // What the tab opens by default.
        jobs.MapGet("/latest", async (RoadmapDbContext db) =>
        {
            var run = await db.JobRuns.AsNoTracking().Include(r => r.Postings)
                .OrderByDescending(r => r.RunDate).FirstOrDefaultAsync();
            return run is null ? Results.NotFound() : Results.Ok(ToJobRunDto(run));
        });

        jobs.MapGet("/{date}", async (string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var d)) return Results.BadRequest("Invalid date. Use YYYY-MM-DD.");
            var run = await db.JobRuns.AsNoTracking().Include(r => r.Postings)
                .FirstOrDefaultAsync(r => r.RunDate == d);
            return run is null ? Results.NotFound() : Results.Ok(ToJobRunDto(run));
        });

        // Drop a whole day. import_job_run can only replace a date, never remove one, which
        // leaves a run created by mistake with no way out. Deleting takes the postings with it —
        // including their tailored CVs and any application outcomes recorded against them, which
        // are the one thing here the user typed rather than the pipeline.
        jobs.MapDelete("/{date}", async (string date, RoadmapDbContext db) =>
        {
            if (!DateOnly.TryParse(date, out var d)) return Results.BadRequest("Invalid date. Use YYYY-MM-DD.");
            var run = await db.JobRuns.Include(r => r.Postings).FirstOrDefaultAsync(r => r.RunDate == d);
            if (run is null) return Results.NotFound();
            db.JobPostings.RemoveRange(run.Postings); // cascade would too, but be explicit
            db.JobRuns.Remove(run);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // Binary download for a posting's tailored CV PDF. Kept out of the list JSON
        // (only HasCv ships there); this streams the bytea on demand. Auth is the
        // group's Bearer requirement — the frontend fetches it with the token and
        // triggers a blob download.
        jobs.MapGet("/postings/{postingId:guid}/cv", async (Guid postingId, RoadmapDbContext db, IBlobStore store) =>
        {
            var p = await db.JobPostings.AsNoTracking()
                .Where(x => x.Id == postingId)
                .Select(x => new { x.CvStorageKey, Inline = x.CvStorageKey == null ? x.TailoredCvPdf : null, x.Company })
                .FirstOrDefaultAsync();
            var pdf = p is null ? null : await BlobFiles.LoadAsync(store, p.CvStorageKey, p.Inline);
            if (pdf is null) return Results.NotFound();
            var slug = new string((p!.Company ?? "cv").ToLowerInvariant()
                .Where(c => char.IsLetterOrDigit(c) || c is '-').ToArray());
            return Results.File(pdf, "application/pdf",
                $"cv-{(slug.Length == 0 ? "posting" : slug)}.pdf");
        });

        // Attach (or replace) one posting's tailored CV via multipart upload. This exists
        // because import_job_run inlines CVs as base64 and replaces the whole day in a single
        // call — a run's worth of ~200 KB PDFs is too large to carry that way. Uploading per
        // posting streams the bytes from disk (curl -F), so payload size stops being a limit.
        // Idempotent: re-uploading overwrites the posting's CV. Multipart fields:
        //   file         — the tailored CV PDF (required)
        //   cv_changes   — one-line summary of what the CV changed vs. the master (optional)
        //   cv_fit_score — CV-vs-JD fit, 0–100 (optional)
        //   cv_fit_gaps  — JSON array of {label, points, note} gaps, highest-impact first (optional)
        jobs.MapPost("/postings/{postingId:guid}/cv", async (Guid postingId, HttpRequest request, RoadmapDbContext db, IBlobStore store) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest("Expected multipart/form-data with a 'file' field.");
            var form = await request.ReadFormAsync();
            var file = form.Files["file"];
            if (file is null || file.Length == 0) return Results.BadRequest("Missing 'file' (the tailored CV PDF).");
            if (file.Length > 5 * 1024 * 1024) return Results.BadRequest("CV PDF exceeds 5 MB.");

            var posting = await db.JobPostings.FirstOrDefaultAsync(x => x.Id == postingId);
            if (posting is null) return Results.NotFound();

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            await BlobFiles.StoreAsync(store, posting, BlobFiles.JobCvKey(store, posting.Id), ms.ToArray(), "application/pdf");

            var changes = form["cv_changes"].ToString();
            if (!string.IsNullOrWhiteSpace(changes)) posting.CvChangeList = changes;

            var fitScoreRaw = form["cv_fit_score"].ToString();
            if (int.TryParse(fitScoreRaw, out var fitScore)) posting.CvFitScore = Math.Clamp(fitScore, 0, 100);

            var fitGaps = form["cv_fit_gaps"].ToString();
            if (!string.IsNullOrWhiteSpace(fitGaps)) posting.CvFitGaps = fitGaps;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                postingId = posting.Id,
                company = posting.Company,
                bytes = posting.CvSizeBytes,
                hasChanges = posting.CvChangeList != null,
                fitScore = posting.CvFitScore,
                gapCount = CvFitGapsJson.Parse(posting.CvFitGaps).Count
            });
        }).DisableAntiforgery();

        // Record what happened to an application. This is the pipeline's only
        // feedback loop: without it a run that produced nothing anyone replied
        // to is indistinguishable on disk from one that landed interviews, so
        // "is this a supply problem, a staleness problem or a CV problem?" has
        // no answer. Later analysis reads these back to ask which sources,
        // scores and buckets actually convert.
        //
        // PATCH semantics: only the fields present in the body are written, so
        // updating a status leaves the notes alone. An explicitly empty string
        // clears a field — that is how you undo a wrong date.
        jobs.MapPatch("/postings/{postingId:guid}/application",
            async (Guid postingId, UpdateApplicationRequest body, RoadmapDbContext db) =>
        {
            var posting = await db.JobPostings.FirstOrDefaultAsync(x => x.Id == postingId);
            if (posting is null) return Results.NotFound();

            if (body.ApplicationStatus is not null)
                posting.ApplicationStatus = string.IsNullOrWhiteSpace(body.ApplicationStatus)
                    ? null
                    : body.ApplicationStatus.Trim().ToLowerInvariant();

            if (body.AppliedAt is not null)
            {
                if (!TryParseNullableDate(body.AppliedAt, out var applied))
                    return Results.BadRequest("Invalid applied_at. Use YYYY-MM-DD or an empty string to clear.");
                posting.AppliedAt = applied;
            }

            if (body.RespondedAt is not null)
            {
                if (!TryParseNullableDate(body.RespondedAt, out var responded))
                    return Results.BadRequest("Invalid responded_at. Use YYYY-MM-DD or an empty string to clear.");
                posting.RespondedAt = responded;
            }

            if (body.ApplicationNotes is not null)
                posting.ApplicationNotes = string.IsNullOrWhiteSpace(body.ApplicationNotes)
                    ? null
                    : body.ApplicationNotes;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                postingId = posting.Id,
                company = posting.Company,
                applicationStatus = posting.ApplicationStatus,
                appliedAt = posting.AppliedAt?.ToString("yyyy-MM-dd"),
                respondedAt = posting.RespondedAt?.ToString("yyyy-MM-dd"),
                hasNotes = posting.ApplicationNotes != null,
            });
        });
    }

    // An empty string clears the date; anything else must be a real YYYY-MM-DD.
    private static bool TryParseNullableDate(string raw, out DateOnly? value)
    {
        if (string.IsNullOrWhiteSpace(raw)) { value = null; return true; }
        if (DateOnly.TryParse(raw, out var d)) { value = d; return true; }
        value = null;
        return false;
    }

    private static JobRunDto ToJobRunDto(JobRun r) => new(
        r.Id, r.RunDate.ToString("yyyy-MM-dd"), r.Queries, r.MaxAgeDays, r.RawCount, r.CreatedAt,
        r.Postings.OrderBy(p => p.SortOrder).Select(p => new JobPostingDto(
            p.Id, p.Title, p.Company, p.Url, p.Source, p.Location,
            p.PostedAt?.ToString("yyyy-MM-dd"), p.Description, p.Bucket,
            p.SeniorityClass, p.AiKeywordHits, p.GeoHints, p.Queries,
            p.Score, p.Reasoning, p.SortOrder,
            p.HasCv, p.CvChangeList,
            p.CvFitScore, CvFitGapsJson.Parse(p.CvFitGaps),
            p.ApplicationStatus, p.AppliedAt?.ToString("yyyy-MM-dd"),
            p.RespondedAt?.ToString("yyyy-MM-dd"), p.ApplicationNotes)).ToList());

    // ===== Habit streak computation =====
    /// <summary>
    /// Compute current streak, best streak, and whether 21-day formation is achieved.
    /// Grace rule: 1 miss allowed per rolling 7-day window.
    /// </summary>
    private static (int Current, int Best, bool Formed) ComputeStreak(List<HabitCheck> checks, List<DateOnly> sprintDates)
    {
        var checkSet = checks.Where(c => c.IsChecked).Select(c => c.Date).ToHashSet();
        int current = 0, best = 0, missesInWindow = 0;
        var window = new Queue<bool>();

        foreach (var d in sprintDates)
        {
            var done = checkSet.Contains(d);
            window.Enqueue(done);
            if (!done) missesInWindow++;

            // Maintain 7-day rolling window
            if (window.Count > 7)
            {
                var removed = window.Dequeue();
                if (!removed) missesInWindow--;
            }

            // Streak breaks if more than 1 miss in the window
            if (missesInWindow > 1)
            {
                best = Math.Max(best, current);
                // Reset: count consecutive from the end of current window
                current = 0;
                // Recount from recent days in window
                foreach (var w in window) { if (w) current++; else current = 0; }
            }
            else if (done)
            {
                current++;
            }
            // A graced miss (the 1 allowed per rolling week) keeps the streak alive
            // but must not grow it — only checked days count.
        }
        best = Math.Max(best, current);
        return (current, best, best >= 21);
    }

    private static SprintHabitDto BuildSprintHabitDto(SprintHabit sh, List<DateOnly> sprintDates)
    {
        var (current, best, formed) = ComputeStreak(sh.Checks.ToList(), sprintDates);
        return new SprintHabitDto(sh.Id, sh.HabitId, sh.Habit.Name, sh.IsPaused, current, best, formed,
            sprintDates.Select(d => {
                var c = sh.Checks.FirstOrDefault(x => x.Date == d);
                return new HabitCheckDto(d.ToString("yyyy-MM-dd"), c?.IsChecked ?? false);
            }).ToList());
    }

    private record DayOverride(int StartMinute, int DurationMinutes);
    private record TemplateData(List<int> Days, int StartMinute, int DurationMinutes, Dictionary<int, DayOverride>? PerDay)
    {
        public int GetStartMinute(int dow) => PerDay != null && PerDay.TryGetValue(dow, out var o) ? o.StartMinute : StartMinute;
        public int GetDurationMinutes(int dow) => PerDay != null && PerDay.TryGetValue(dow, out var o) ? o.DurationMinutes : DurationMinutes;
    }

    private static TemplateData? ParseTemplate(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json); var r = doc.RootElement;
            var days = r.GetProperty("days").EnumerateArray().Select(e => e.GetInt32()).ToList();
            var startMinute = r.GetProperty("startMinute").GetInt32();
            var durationMinutes = r.GetProperty("durationMinutes").GetInt32();
            Dictionary<int, DayOverride>? perDay = null;
            if (r.TryGetProperty("perDay", out var pd) && pd.ValueKind == JsonValueKind.Object)
            {
                perDay = new Dictionary<int, DayOverride>();
                foreach (var prop in pd.EnumerateObject())
                {
                    if (int.TryParse(prop.Name, out var dayNum))
                    {
                        var sm = prop.Value.TryGetProperty("startMinute", out var smv) ? smv.GetInt32() : startMinute;
                        var dm = prop.Value.TryGetProperty("durationMinutes", out var dmv) ? dmv.GetInt32() : durationMinutes;
                        perDay[dayNum] = new DayOverride(sm, dm);
                    }
                }
            }
            return new TemplateData(days, startMinute, durationMinutes, perDay);
        }
        catch { return null; }
    }

    private static IResult BlockResult(ScheduleBlockLogic.Result r) => r.Outcome switch
    {
        ScheduleBlockLogic.Outcome.Ok => Results.NoContent(),
        ScheduleBlockLogic.Outcome.NotFound => Results.NotFound(),
        _ => Results.BadRequest(r.Error),
    };

    /// <summary>Anything unrecognised (including null) is a queue — the mode blocks have always had.</summary>
    private static ScheduleBlockMode ParseBlockMode(string? mode) =>
        Enum.TryParse<ScheduleBlockMode>(mode, ignoreCase: true, out var m) ? m : ScheduleBlockMode.Queue;

    // --- Nutrition helpers ---

    private static bool TryParseSlot(string? slot, out MealSlot value)
    {
        if (string.IsNullOrWhiteSpace(slot)) { value = MealSlot.Breakfast; return true; }
        return Enum.TryParse(slot, true, out value);
    }

    // Trims every line and drops the blanks — the UI sends lists as free text areas.
    private static List<string> CleanList(List<string>? raw) =>
        raw is null ? [] : [.. raw.Select(s => (s ?? "").Trim()).Where(s => s.Length > 0)];

    // Negative macros are meaningless; clamp rather than reject so a typo doesn't lose the meal.
    private static int? NonNegative(int? v) => v is null ? null : Math.Max(0, v.Value);

    private static void ApplyMeal(Meal meal, SaveMealRequest req, string name)
    {
        meal.Name = name;
        meal.Summary = string.IsNullOrWhiteSpace(req.Summary) ? null : req.Summary.Trim();
        meal.Ingredients = CleanList(req.Ingredients);
        meal.Steps = CleanList(req.Steps);
        meal.Calories = NonNegative(req.Calories);
        meal.ProteinG = NonNegative(req.ProteinG);
        meal.CarbsG = NonNegative(req.CarbsG);
        meal.FatG = NonNegative(req.FatG);
        meal.PrepMinutes = NonNegative(req.PrepMinutes);
        meal.Tags = CleanList(req.Tags);
        if (req.IsFavorite is not null) meal.IsFavorite = req.IsFavorite.Value;
    }

    private static MealDto ToMealDto(Meal m, MealLogic.ImageMeta? image = null) => MealLogic.ToDto(m, image);

    private static SprintDto ToSprintDto(Sprint s) => new(s.Id, s.Name,
        s.StartDate.ToString("yyyy-MM-dd"), s.EndDate.ToString("yyyy-MM-dd"), s.IsOpen, s.IsStarted, s.RelaxDays,
        s.ScoringMode.ToString());

    private static double GetRemaining(RoadmapNode item, Dictionary<Guid, double> allTimeLogged)
    {
        if (!item.TotalSize.HasValue) return double.MaxValue;
        var logged = allTimeLogged.GetValueOrDefault(item.Id, 0);
        return Math.Max(0, item.TotalSize.Value - logged);
    }

    /// <summary>
    /// Project whether an item reaches its total size before the plan runs out, and on which day.
    ///
    /// A day is counted exactly once. Days already lived count what was actually logged — that
    /// work is already inside <paramref name="totalLogged"/> — and only the unlived part of the
    /// plan is still ahead: everything after <paramref name="cutoff"/>, plus whatever is left of
    /// the cutoff day's own sessions once the work already done that day is subtracted.
    ///
    /// Counting the frozen (past) half of the plan on top of the logs it produced would credit
    /// the same units twice and finish items early, and would credit sessions that were skipped
    /// outright as if they had happened. <paramref name="cutoff"/> is null for a draft sprint,
    /// which is pure projection with no lived days to double-count.
    /// </summary>
    private static (bool WillComplete, string? ProjectedDate) ProjectCompletion(
        double totalSize, double totalLogged, double loggedOnCutoffDay,
        IEnumerable<(DateOnly Date, double PlannedUnits)> plan, DateOnly? cutoff)
    {
        var running = totalLogged;
        var alreadyDoneToday = loggedOnCutoffDay;

        foreach (var p in plan.OrderBy(p => p.Date))
        {
            var credit = p.PlannedUnits;
            if (cutoff is DateOnly c)
            {
                if (p.Date < c) continue;
                if (p.Date == c)
                {
                    var covered = Math.Min(credit, alreadyDoneToday);
                    credit -= covered;
                    alreadyDoneToday -= covered;
                }
            }
            running += credit;
            if (running >= totalSize) return (true, p.Date.ToString("yyyy-MM-dd"));
        }
        return (false, null);
    }

    /// <summary>
    /// Lightweight plan entry used for both snapshot persistence and on-the-fly projection.
    /// Exactly one of <paramref name="NodeId"/> / <paramref name="BlockId"/> is set: a session
    /// belongs to an item, or — for a Pool block — to the block itself.
    /// </summary>
    internal record ComputedPlanEntry(Guid? NodeId, Guid? BlockId, DateOnly Date, int StartMinute,
        int DurationMinutes, double PlannedUnits, double PointsPerUnit);

    /// <summary>
    /// What a Pool block draws from: its active, still-open items, priced in **hours**.
    ///
    /// A pool mixes items whose units do not add up — pages, episodes, minutes — so nothing
    /// unit-shaped can be averaged across it. Hours are the one thing every item shares: an
    /// hour of a session is an hour whatever you spend it on. So a pool plans in hours and
    /// prices them at the average points-per-hour of its items (each item's own
    /// <c>UnitsPerHour × PointsPerUnit</c>). Units reappear only where they mean something —
    /// when you log against one item, and in the per-item breakdown.
    ///
    /// Items with no rate cannot be converted to hours, so they get no vote on the average and
    /// do not extend the pool's life — but they stay in <see cref="Items"/>, because you can
    /// still pick them when logging.
    /// </summary>
    private record PoolPlan(List<RoadmapNode> Items, double AvgPointsPerHour, double RemainingHours);

    /// <summary>The unit every pool speaks in. Items keep their own; the block does not have one.</summary>
    private const string PoolUnit = "hour";

    /// <summary>
    /// What an item's logged units are worth in hours, at the rate it declares. This is what
    /// makes a pool's progress addable across items that measure themselves differently.
    /// </summary>
    private static double UnitsToHours(RoadmapNode item, double units) =>
        item.UnitsPerHour is > 0 ? units / item.UnitsPerHour.Value : 0;

    /// <summary>
    /// Read a Pool block's current pool. Null when nothing in it can be planned, which is what
    /// takes the block off the schedule.
    /// </summary>
    private static PoolPlan? BuildPool(ScheduleBlock block, Dictionary<Guid, double> allTimeLogged)
    {
        var active = block.Items
            .Where(n => n.IsActionable && n.IsActiveInBlock
                && (n.Status == ActionItemStatus.Active || n.Status == ActionItemStatus.NotStarted))
            .OrderBy(n => n.BlockSortOrder).ToList();
        var rated = active.Where(n => n.UnitsPerHour is > 0).ToList();
        if (rated.Count == 0) return null;
        return new PoolPlan(active,
            rated.Average(n => n.UnitsPerHour!.Value * (n.PointsPerUnit ?? 0)),
            // How many hours of work are left in the pool, whichever items hold them. An
            // unsized item is open-ended and keeps the pool alive on its own.
            rated.Sum(n => n.TotalSize.HasValue
                ? UnitsToHours(n, GetRemaining(n, allTimeLogged))
                : double.MaxValue));
    }

    /// <summary>
    /// Compute queue-aware, capped plan entries for a sprint date range.
    /// Uses schedule blocks for queued items and self-scheduled items for the rest.
    ///
    /// <paramref name="completionBoundaries"/> switches this into re-plan mode. Without it
    /// (Start Sprint, draft projection) completed items are simply dropped. With it, an item
    /// completed on or after the first date still owns its slots up to its completion day —
    /// so hitting Complete today leaves today's session with that item and hands the next
    /// queued item the *following* scheduled day, matching the daily schedule view.
    ///
    /// <paramref name="stopsClose"/> extends that to a stop or a pause, and only the sprint's
    /// commitment asks for it. There, an item stopped mid-sprint has to keep the sessions it was
    /// committed to up to the day it was stopped — those were promised and not delivered, and a
    /// stop must not refund them — while everything after that day passes to whatever was queued
    /// behind it. The daily schedule wants the opposite and leaves this off: a stopped item drops
    /// out of the queue at once, so the next item takes today's session.
    /// </summary>
    internal static List<ComputedPlanEntry> ComputeSprintPlan(
        List<RoadmapNode> allNodes, List<ScheduleBlock> blocks, List<DateOnly> dates, Dictionary<Guid, double> allTimeLogged,
        HashSet<string>? relaxDays = null, Dictionary<Guid, DateOnly>? completionBoundaries = null,
        bool stopsClose = false)
    {
        var entries = new List<ComputedPlanEntry>();
        if (dates.Count == 0) return entries;

        var blockItemIds = new HashSet<Guid>();
        var relaxSet = relaxDays ?? [];
        var planFrom = dates[0];
        var beforePlan = planFrom > DateOnly.MinValue ? planFrom.AddDays(-1) : DateOnly.MinValue;

        // The day a completed item stops occupying the schedule, or null when the item is
        // still open. Completions that landed before the re-planned window free their slots
        // immediately; completions from planFrom onward keep them through the completion day.
        // Statuses that close an item: it stops consuming its remainder, but may still hold the
        // sessions it was already scheduled for, up to the day it closed.
        bool Closes(ActionItemStatus st) => st == ActionItemStatus.Completed
            || (stopsClose && st is ActionItemStatus.Stopped or ActionItemStatus.Paused);

        DateOnly? OccupiedThrough(RoadmapNode n)
        {
            if (!Closes(n.Status)) return null;
            if (completionBoundaries is null) return beforePlan;
            return completionBoundaries.TryGetValue(n.Id, out var b) ? b : beforePlan;
        }

        // Schedule block queues
        foreach (var block in blocks)
        {
            var blockTmpl = ParseTemplate(block.ScheduleTemplate); if (blockTmpl is null) continue;

            if (block.Mode == ScheduleBlockMode.Pool)
            {
                // The block owns the session and its items are interchangeable, so there is no
                // "current item" to plan against — and no shared unit to plan in. The session is
                // simply its own length in hours, priced at the pool's average points-per-hour,
                // frozen with everything else at Start Sprint. That is why activating an item
                // mid-sprint cannot move what the sprint promised.
                foreach (var item in block.Items) blockItemIds.Add(item.Id);
                var pool = BuildPool(block, allTimeLogged);
                if (pool is null) continue;

                // The pool runs dry as a whole: sessions keep coming until the hours left across
                // its active items are used up, no matter which items those hours sit in.
                var poolRemaining = pool.RemainingHours;
                foreach (var date in dates)
                {
                    if (poolRemaining <= 0.01) break;
                    var pdow = (int)date.DayOfWeek;
                    if (!blockTmpl.Days.Contains(pdow)) continue;
                    if (relaxSet.Contains(date.ToString("yyyy-MM-dd"))) continue;

                    var poolDur = blockTmpl.GetDurationMinutes(pdow);
                    var poolHours = Math.Min(poolDur / 60.0, poolRemaining);
                    if (poolHours <= 0) break;
                    entries.Add(new ComputedPlanEntry(null, block.Id, date, blockTmpl.GetStartMinute(pdow),
                        poolDur, Math.Round(poolHours, 3), pool.AvgPointsPerHour));
                    poolRemaining -= poolHours;
                }
                continue;
            }

            var queue = block.Items
                .Where(n => n.IsActionable && (n.Status == ActionItemStatus.Active || n.Status == ActionItemStatus.NotStarted
                    || (Closes(n.Status) && OccupiedThrough(n) >= planFrom)))
                .OrderBy(n => n.BlockSortOrder).ToList();
            if (queue.Count == 0) continue;

            foreach (var item in queue) blockItemIds.Add(item.Id);

            int qi = 0;
            double remainingForCurrent = GetRemaining(queue[qi], allTimeLogged);

            foreach (var date in dates)
            {
                var ddow = (int)date.DayOfWeek;
                if (!blockTmpl.Days.Contains(ddow)) continue;
                if (relaxSet.Contains(date.ToString("yyyy-MM-dd"))) continue;

                // Step past anything that should no longer hold this session: an item whose
                // completion day has passed, or one with nothing left to schedule. Neither may
                // burn a day on its way out — the next item takes the session instead.
                while (qi < queue.Count)
                {
                    var head = queue[qi];
                    // A finished item holds its slot until its completion day whatever is left of
                    // it. A stopped one holds its slot only while it still has something to plan:
                    // otherwise it would sit on days it can contribute nothing to, and those
                    // sessions would fall out of the sprint's plan entirely.
                    var spent = OccupiedThrough(head) is DateOnly done
                        ? date > done || (head.Status != ActionItemStatus.Completed && remainingForCurrent <= 0.01)
                        : remainingForCurrent <= 0.01;
                    if (!spent) break;
                    qi++;
                    if (qi < queue.Count) remainingForCurrent = GetRemaining(queue[qi], allTimeLogged);
                }
                if (qi >= queue.Count) break;

                var item = queue[qi];
                var dur = blockTmpl.GetDurationMinutes(ddow);
                var rawPlanned = item.UnitsPerHour.HasValue ? (dur / 60.0) * item.UnitsPerHour.Value : 0;
                // A finished item keeps the session it was scheduled for whole: "remaining" is
                // meaningless once it is done, since it may have been completed short of its
                // size. A stopped one is not the same — it was never going to be planned past
                // its size, so its sessions stay capped and keep consuming what is left of it.
                var finished = item.Status == ActionItemStatus.Completed;
                var actualPlanned = finished ? rawPlanned : Math.Min(rawPlanned, remainingForCurrent);

                if (actualPlanned > 0)
                    entries.Add(new ComputedPlanEntry(item.Id, null, date, blockTmpl.GetStartMinute(ddow), dur,
                        Math.Round(actualPlanned, 2), item.PointsPerUnit ?? 0));

                if (!finished) remainingForCurrent -= actualPlanned;
            }
        }

        // Self-scheduled items (have their own ScheduleTemplate, NOT in any block)
        foreach (var n in allNodes.Where(n => n.IsActionable && n.ScheduleTemplate != null
            && !blockItemIds.Contains(n.Id)
            && (n.Status == ActionItemStatus.Active || n.Status == ActionItemStatus.NotStarted
                || (Closes(n.Status) && OccupiedThrough(n) >= planFrom))))
        {
            var tmpl = ParseTemplate(n.ScheduleTemplate); if (tmpl is null) continue;
            var occupiedThrough = OccupiedThrough(n);
            var remaining = GetRemaining(n, allTimeLogged);
            foreach (var date in dates)
            {
                if (occupiedThrough.HasValue) { if (date > occupiedThrough.Value) break; }
                else if (remaining <= 0.01) break;
                var ddow = (int)date.DayOfWeek;
                if (!tmpl.Days.Contains(ddow)) continue;
                if (relaxSet.Contains(date.ToString("yyyy-MM-dd"))) continue;
                var dur = tmpl.GetDurationMinutes(ddow);
                var rawPlanned = n.UnitsPerHour.HasValue ? (dur / 60.0) * n.UnitsPerHour.Value : 0;
                var actualPlanned = occupiedThrough.HasValue ? rawPlanned : Math.Min(rawPlanned, remaining);
                entries.Add(new ComputedPlanEntry(n.Id, null, date, tmpl.GetStartMinute(ddow), dur,
                    Math.Round(actualPlanned, 2), n.PointsPerUnit ?? 0));
                if (!occupiedThrough.HasValue) remaining -= actualPlanned;
            }
        }

        return entries;
    }

    // ===== Sprint commitment (the frozen baseline) =====

    /// <summary>
    /// Freeze the planner's inputs so the sprint's commitment can be rebuilt later without
    /// picking up anything that happened since.
    ///
    /// Statuses are rewound to the sprint's first morning rather than taken as they stand.
    /// That matters whenever this runs mid-sprint (a sprint started before commitments
    /// existed, or a repair): an item finished on day three is Completed *now*, but recording
    /// it that way would read as "already done before the sprint opened" and strike its whole
    /// commitment, handing its days to whatever queues behind it.
    /// </summary>
    internal static async Task<PlanSnapshot> BuildPlanSnapshotAsync(RoadmapDbContext db, Sprint sprint)
    {
        var nodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == sprint.RoadmapId)
            .OrderBy(n => n.SortOrder).ToListAsync();
        var blocks = await db.ScheduleBlocks.AsNoTracking().Include(sb => sb.Items)
            .Where(sb => sb.RoadmapId == sprint.RoadmapId).ToListAsync();
        var loggedBefore = await LoggedBeforeAsync(db, sprint.RoadmapId, sprint.StartDate);

        // The status an item held when the sprint opened is the OldStatus of its first change
        // on or after that morning; no such change means it still holds the status it opened with.
        var startUtc = AppClock.StartOfDayUtc(sprint.StartDate);
        var since = await db.StatusChanges.AsNoTracking()
            .Where(s => s.RoadmapId == sprint.RoadmapId && s.ChangedAt >= startUtc)
            .Select(s => new { s.NodeId, s.OldStatus, s.ChangedAt }).ToListAsync();
        var statusAtStart = since.GroupBy(s => s.NodeId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.ChangedAt).First().OldStatus);

        return new PlanSnapshot(
            sprint.StartDate.ToString("yyyy-MM-dd"),
            sprint.EndDate.ToString("yyyy-MM-dd"),
            [.. ParseRelaxDays(sprint.RelaxDays)],
            blocks.Select(b => new SnapshotBlock(b.Id, b.ScheduleTemplate,
                b.Items.OrderBy(i => i.BlockSortOrder).Select(i => i.Id).ToList(), b.Mode)).ToList(),
            nodes.Where(n => n.IsActionable).Select(n => new SnapshotNode(n.Id, n.TotalSize, n.UnitsPerHour,
                n.PointsPerUnit, n.ScheduleTemplate, n.ScheduleBlockId, n.BlockSortOrder, n.SortOrder,
                statusAtStart.GetValueOrDefault(n.Id, n.Status), n.IsActiveInBlock)).ToList(),
            loggedBefore.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value));
    }

    /// <summary>
    /// One line of the sprint's commitment: what this item was on the hook for on this day.
    /// </summary>
    internal record BaselineEntry(Guid? NodeId, Guid? BlockId, DateOnly Date, int DurationMinutes,
        double PlannedUnits, double PointsPerUnit);

    /// <summary>
    /// Rebuild the sprint's commitment from its frozen inputs.
    ///
    /// Almost everything is taken from the snapshot — rates, schedules, queue order, the window —
    /// so changing a rate mid-sprint cannot move what you are measured against. Item *sizes* are
    /// re-read from the live items, because a corrected estimate is allowed to reshape the
    /// commitment: it is rebuilt as though you had estimated correctly before the sprint began.
    ///
    /// Relax days are the other exception, by the user's call: a day declared off while the
    /// sprint runs takes its sessions out of the commitment, exactly as the day view already
    /// does. A running sprint reads them live; an ended one reads the snapshot, which
    /// <see cref="ReplanStartedSprintsAsync"/> keeps in step while the sprint runs.
    ///
    /// An item closed by hand before reaching its amount is treated as having been that big all
    /// along — its true size is what it actually took. Work done faster than planned is *not* a
    /// size correction and changes nothing here; that surfaces as bonus instead.
    /// </summary>
    private static async Task<List<BaselineEntry>> ComputeCommitmentAsync(
        RoadmapDbContext db, Sprint sprint, PlanSnapshot snap)
    {
        var live = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == sprint.RoadmapId)
            .Select(n => new { n.Id, n.TotalSize, n.Status }).ToDictionaryAsync(n => n.Id);
        var loggedAll = await db.WorkLogs.AsNoTracking().Where(w => w.RoadmapId == sprint.RoadmapId)
            .GroupBy(w => w.NodeId).Select(g => new { g.Key, Total = g.Sum(w => w.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);

        // A stop or a pause is the one status change the commitment follows. It does not refund
        // anything: the item keeps every session it was committed to up to the day it stopped, and
        // only the days after that pass to whatever is queued behind it. A completion is never
        // followed — copying it over the frozen status would delete the obligation at the moment
        // it was met.
        ActionItemStatus StatusFor(SnapshotNode s) =>
            live.TryGetValue(s.Id, out var cur)
            && cur.Status is ActionItemStatus.Stopped or ActionItemStatus.Paused
                ? cur.Status : s.Status;

        double? CorrectedSize(SnapshotNode s)
        {
            if (!live.TryGetValue(s.Id, out var cur)) return s.TotalSize; // deleted since — keep the estimate
            var size = cur.TotalSize;                                     // picks up edits in either direction
            // Closed by hand short of its amount: the estimate was too big, and the real size is
            // what the item took. Auto-completion at (or past) the amount leaves it untouched.
            if (cur.Status == ActionItemStatus.Completed && size.HasValue)
                size = Math.Min(size.Value, loggedAll.GetValueOrDefault(s.Id, 0));
            return size;
        }

        var nodes = snap.Nodes.Select(s => new RoadmapNode
        {
            Id = s.Id, RoadmapId = sprint.RoadmapId, IsActionable = true,
            Status = StatusFor(s), TotalSize = CorrectedSize(s), UnitsPerHour = s.UnitsPerHour,
            PointsPerUnit = s.PointsPerUnit, ScheduleTemplate = s.ScheduleTemplate,
            ScheduleBlockId = s.BlockId, BlockSortOrder = s.BlockSortOrder, SortOrder = s.SortOrder,
            IsActiveInBlock = s.IsActiveInBlock ?? true
        }).OrderBy(n => n.SortOrder).ToList();
        var byId = nodes.ToDictionary(n => n.Id);

        var blocks = snap.Blocks.Select(b => new ScheduleBlock
        {
            Id = b.Id, RoadmapId = sprint.RoadmapId, ScheduleTemplate = b.ScheduleTemplate, Mode = b.Mode,
            Items = b.ItemIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList()
        }).ToList();

        var start = DateOnly.Parse(snap.StartDate);
        var end = DateOnly.Parse(snap.EndDate);
        var dates = new List<DateOnly>();
        for (var d = start; d <= end; d = d.AddDays(1)) dates.Add(d);

        var loggedBefore = snap.LoggedBefore
            .Where(kv => Guid.TryParse(kv.Key, out _))
            .ToDictionary(kv => Guid.Parse(kv.Key), kv => kv.Value);

        var relaxDays = sprint.EndDate >= AppClock.Today() ? ParseRelaxDays(sprint.RelaxDays) : [.. snap.RelaxDays];
        var computed = ComputeSprintPlan(nodes, blocks, dates, loggedBefore, relaxDays,
            await LoadCompletionBoundariesAsync(db, sprint.RoadmapId), stopsClose: true);
        // The rate a session was priced at is decided by the planner — an item's own for a
        // per-item session, the pool's frozen average for a block one — so it comes straight out.
        return computed.Select(c => new BaselineEntry(c.NodeId, c.BlockId, c.Date, c.DurationMinutes,
            c.PlannedUnits, c.PointsPerUnit)).ToList();
    }

    // ===== Weighted scoring (ScoringMode.Weighted sprints) =====

    /// <summary>
    /// The day-by-day prices of a Weighted sprint. Every committed key (item id, or pool block
    /// id) has a price per unit (per hour for a pool) for every sprint day; anything absent —
    /// bonus work the sprint never committed to — is priced at its nominal rate, exactly as in
    /// Fixed scoring.
    /// </summary>
    internal sealed class WeightedPricing
    {
        /// <summary>(committed key, date) → (settled price per unit that day, the coefficient the
        /// key was given that morning).</summary>
        public required Dictionary<(Guid Key, DateOnly Date), (double Price, double Weight)> Prices { get; init; }
        /// <summary>Pool-block membership: node id → its Pool block's id.</summary>
        public required Dictionary<Guid, Guid> PoolOfNode { get; init; }
        /// <summary>Live UnitsPerHour of pool members, for converting their logs to hours.</summary>
        public required Dictionary<Guid, double?> MemberUnitsPerHour { get; init; }

        public double PriceFor(Guid key, DateOnly date, double fallbackPpu) =>
            Prices.TryGetValue((key, date), out var p) ? p.Price : fallbackPpu;

        /// <summary>Nominal points-per-unit of each committed key, the baseline the badge
        /// compares against.</summary>
        public required Dictionary<Guid, double> NominalPpu { get; init; }

        /// <summary>Today's coefficient as a percent: 112 = a unit pays 12% more than usual
        /// once the boost is funded, 92 = 8% less, 100 = neutral. Null for keys the sprint never
        /// committed to (bonus work — always nominal).</summary>
        public double? PricePercentFor(Guid key, DateOnly date) =>
            Prices.TryGetValue((key, date), out var p) ? Math.Round(p.Weight * 100, 0) : null;

        /// <summary>What a unit is worth today at the key's coefficient — the figure to preview
        /// a log with. The settled price can be lower for a boosted key until overdone work
        /// funds it.</summary>
        public double TargetPriceFor(Guid key, DateOnly date, double fallbackPpu) =>
            Prices.TryGetValue((key, date), out var p) ? NominalPpu.GetValueOrDefault(key) * p.Weight : fallbackPpu;

        /// <summary>
        /// What one work log is worth in points. A pool member's log is converted to hours at
        /// the member's own rate and priced at the block's day price; an item's log is priced
        /// at the item's day price. <paramref name="fallbackPpu"/> is the nominal
        /// points-per-unit used when the log's key was never committed (bonus — full value).
        /// </summary>
        public double LogPoints(Guid nodeId, DateOnly date, double amount, double fallbackPpu)
        {
            if (PoolOfNode.TryGetValue(nodeId, out var blockId))
            {
                if (!Prices.ContainsKey((blockId, date))) return amount * fallbackPpu;
                var uph = MemberUnitsPerHour.GetValueOrDefault(nodeId);
                var hours = uph is > 0 ? amount / uph.Value : 0;
                return hours * Prices[(blockId, date)].Price;
            }
            return amount * PriceFor(nodeId, date, fallbackPpu);
        }
    }

    /// <summary>
    /// The most an overdone item can give up (so its coefficient never drops below 0.3), and the
    /// shortfall at which an underdone item's claim saturates (so the most it can be raised to is
    /// 1 + 2 = 3). Both are 70%: the two limits are the same distance from the plan.
    /// </summary>
    private const double MaxTake = 0.7, FullClaimAt = 0.7, MaxRaise = 2.0;

    /// <summary>
    /// How far an item is from its plan as a fraction, positive when overdone and negative when
    /// underdone: <paramref name="done"/> minus <paramref name="due"/> (both up to the end of the
    /// previous day), over the larger of the plan so far and one week's worth of the item's plan.
    /// The week floor keeps the first days sane — against a single day's plan, one extra hour is
    /// "100% overdone" — and stops mattering once the sprint has run a week.
    /// </summary>
    private static double Deviation(double due, double done, double weekPlan)
    {
        var basis = Math.Max(due, weekPlan);
        return basis > 0 ? (done - due) / basis : 0;
    }

    /// <summary>
    /// Price every sprint day of a Weighted sprint.
    ///
    /// Each morning every committed key is sorted by how it stands against its plan so far
    /// (see <see cref="Deviation"/>): overdone, underdone, or on plan. Overdone keys give up a
    /// share of their points in proportion to how far over they are, at most 70%. That forms a
    /// bank, which is split between the underdone keys planned today in proportion to how far
    /// under they are (saturating at 70% under) × their planned points today, so equally
    /// underdone keys get the same coefficient and dearer ones more points. On-plan keys are
    /// untouched at ×1.
    ///
    /// The rules that fell out of designing it:
    /// <list type="bullet">
    /// <item>Doing exactly the day's plan earns exactly the day's planned points: what overdone
    /// keys give up of their planned points is exactly what underdone keys receive.</item>
    /// <item>Coefficients stay within 0.3..3, and move continuously with history: an underdone
    /// key can absorb at most 1 + 2u, and only as much as the underdone keys can absorb is ever
    /// taken, so a barely-underdone key never swallows the whole bank.</item>
    /// <item>Delaying never pays. A boost is paid only out of penalties actually paid the same
    /// day, recomputed on every log, so no ordering of early and late work beats doing the same
    /// work on time. (Paying behind items more than their nominal rate out of thin air is what
    /// made delay pay under the previous scheme.)</item>
    /// </list>
    ///
    /// None of this touches what was planned: the day plans and the sprint's planned total all
    /// come from the frozen commitment at nominal rates. Only earned points move.
    ///
    /// Returns null for anything but a started Weighted sprint.
    /// </summary>
    internal static async Task<WeightedPricing?> ComputeWeightedPricingAsync(RoadmapDbContext db, Sprint sprint)
    {
        if (sprint.ScoringMode != ScoringMode.Weighted || !sprint.IsStarted) return null;
        var snap = await GetOrCapturePlanInputsAsync(db, sprint, persist: false);
        if (snap is null) return null;

        // The same window-bounded commitment Performance is scored against.
        var commitment = (await ComputeCommitmentAsync(db, sprint, snap))
            .Where(c => c.Date >= sprint.StartDate && c.Date <= sprint.EndDate)
            .ToList();

        var poolBlocks = await db.ScheduleBlocks.AsNoTracking().Include(b => b.Items)
            .Where(b => b.RoadmapId == sprint.RoadmapId && b.Mode == ScheduleBlockMode.Pool).ToListAsync();
        var poolOfNode = new Dictionary<Guid, Guid>();
        var memberUph = new Dictionary<Guid, double?>();
        foreach (var pb in poolBlocks)
            foreach (var pi in pb.Items) { poolOfNode[pi.Id] = pb.Id; memberUph[pi.Id] = pi.UnitsPerHour; }

        var logs = await db.WorkLogs.AsNoTracking()
            .Where(w => w.SprintId == sprint.Id && w.Date >= sprint.StartDate && w.Date <= sprint.EndDate)
            .ToListAsync();

        // Everything below is in "commitment units": an item's own unit, a pool's hours.
        var committedKeys = new HashSet<Guid>();
        var nominalPpu = new Dictionary<Guid, double>();
        var plannedOnDay = new Dictionary<(Guid, DateOnly), double>();
        foreach (var c in commitment)
        {
            if ((c.NodeId ?? c.BlockId) is not Guid key) continue;
            committedKeys.Add(key);
            nominalPpu[key] = c.PointsPerUnit;
            plannedOnDay[(key, c.Date)] = plannedOnDay.GetValueOrDefault((key, c.Date)) + c.PlannedUnits;
        }

        // A log's units in commitment terms, keyed by what the commitment knows it as.
        var logUnitsOnDay = new Dictionary<(Guid, DateOnly), double>();
        foreach (var w in logs)
        {
            Guid key; double units;
            if (poolOfNode.TryGetValue(w.NodeId, out var blockId))
            {
                key = blockId;
                var uph = memberUph.GetValueOrDefault(w.NodeId);
                units = uph is > 0 ? w.Amount / uph.Value : 0;
            }
            else { key = w.NodeId; units = w.Amount; }
            logUnitsOnDay[(key, w.Date)] = logUnitsOnDay.GetValueOrDefault((key, w.Date)) + units;
        }

        var prices = new Dictionary<(Guid, DateOnly), (double Price, double Weight)>();
        // Where each key stands before the day being priced: what the plan had asked of it and
        // what was logged against it, both up to the end of the previous day, so a day's
        // coefficients never move in response to that day's own logs.
        var doneSoFar = committedKeys.ToDictionary(k => k, _ => 0.0);
        var dueSoFar = committedKeys.ToDictionary(k => k, _ => 0.0);
        var sprintDays = sprint.EndDate.DayNumber - sprint.StartDate.DayNumber + 1;
        var weekPlan = committedKeys.ToDictionary(k => k,
            k => plannedOnDay.Where(p => p.Key.Item1 == k).Sum(p => p.Value) * 7.0 / sprintDays);

        for (var d = sprint.StartDate; d <= sprint.EndDate; d = d.AddDays(1))
        {
            // Overdone keys offer a share of today's planned points (take); underdone keys
            // planned today claim a share of that bank (u, weighted by their planned points).
            var take = new Dictionary<Guid, double>();
            var claim = new Dictionary<Guid, double>();
            foreach (var key in committedKeys)
            {
                var dev = Deviation(dueSoFar[key], doneSoFar[key], weekPlan[key]);
                if (dev > 0) take[key] = Math.Min(dev, MaxTake);
                else if (dev < 0 && plannedOnDay.GetValueOrDefault((key, d)) > 0)
                    claim[key] = Math.Min(-dev, FullClaimAt) / FullClaimAt;
            }
            double PlannedPts(Guid k) => plannedOnDay.GetValueOrDefault((k, d)) * nominalPpu[k];

            // What overdone items planned today would give, and what underdone ones could take
            // (each at most 1 + 2u). Only the smaller of the two changes hands, so a bank that
            // nobody can absorb is never collected and doing exactly the plan still earns
            // exactly the plan: the planned points taken equal the planned points handed out.
            var offered = take.Sum(t => t.Value * PlannedPts(t.Key));
            var capacity = claim.Sum(c => MaxRaise * c.Value * PlannedPts(c.Key));
            var transfer = Math.Min(offered, capacity);
            // Overdone keys not planned today still pay (into the same bank) whenever someone
            // can absorb it; with no underdone key there is nobody to pay, so nobody pays.
            var takeScale = offered > 0 ? transfer / offered : capacity > 0 ? 1 : 0;
            // Each underdone key's share of the planned transfer. Fixed for the day, like every
            // coefficient: nothing logged today moves today's weights.
            var fullShare = claim.ToDictionary(c => c.Key,
                c => capacity > 0 ? MaxRaise * c.Value * PlannedPts(c.Key) * transfer / capacity : 0);

            // Settle the day against what was actually logged, as it stands after the latest
            // log. The coefficients never move during the day; the logs only decide how much of
            // them is paid. Penalties are paid on every unit an overdone key logs; an underdone
            // key earns its fixed share in proportion to how much of today's plan it has done;
            // and shares are only paid out of penalties actually paid today. That last cap is
            // what keeps delay from paying: skipping the overdone item funds nothing.
            var logged = committedKeys.ToDictionary(k => k, k => logUnitsOnDay.GetValueOrDefault((k, d)));
            var penaltiesPaid = take.Sum(t => logged[t.Key] * nominalPpu[t.Key] * t.Value * takeScale);
            var wanted = fullShare.ToDictionary(f => f.Key,
                f => f.Value * Math.Min(1, logged[f.Key] / plannedOnDay[(f.Key, d)]));
            var totalWanted = wanted.Values.Sum();
            var paidRatio = totalWanted > 0 ? Math.Min(1, penaltiesPaid / totalWanted) : 0;

            foreach (var key in committedKeys)
            {
                var ppu = nominalPpu[key];
                double coefficient, price;
                if (take.TryGetValue(key, out var t))
                    price = ppu * (coefficient = 1 - t * takeScale);
                else if (fullShare.TryGetValue(key, out var share))
                {
                    coefficient = 1 + share / PlannedPts(key);
                    price = ppu + (logged[key] > 0 ? wanted[key] * paidRatio / logged[key] : 0);
                }
                else price = ppu * (coefficient = 1);
                // Price: what a unit logged today is worth once the day is settled. Weight: the
                // coefficient it was given this morning, i.e. what it pays once funded.
                prices[(key, d)] = (price, coefficient);
            }

            foreach (var key in committedKeys)
            {
                doneSoFar[key] += logUnitsOnDay.GetValueOrDefault((key, d));
                dueSoFar[key] += plannedOnDay.GetValueOrDefault((key, d));
            }
        }

        return new WeightedPricing { Prices = prices, PoolOfNode = poolOfNode, MemberUnitsPerHour = memberUph, NominalPpu = nominalPpu };
    }

    /// <summary>
    /// Read the sprint's frozen inputs, capturing them from the current state for sprints that
    /// were started before commitments existed. Returns null when there is nothing to freeze.
    /// </summary>
    private static async Task<PlanSnapshot?> GetOrCapturePlanInputsAsync(
        RoadmapDbContext db, Sprint sprint, bool persist)
    {
        if (!string.IsNullOrEmpty(sprint.PlanInputs))
            try { return JsonSerializer.Deserialize<PlanSnapshot>(sprint.PlanInputs); } catch { }

        var snap = await BuildPlanSnapshotAsync(db, sprint);
        if (persist)
        {
            var tracked = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprint.Id);
            if (tracked is not null)
            {
                tracked.PlanInputs = JsonSerializer.Serialize(snap);
                await db.SaveChangesAsync();
            }
        }
        return snap;
    }

    /// <summary>
    /// Work finished strictly before <paramref name="from"/>, per node — the only work that
    /// reduces what is left to schedule from <paramref name="from"/> onward.
    ///
    /// Work logged *inside* the planning window must not be counted here: those days still
    /// carry their own planned sessions, so subtracting the same work from the remainder as
    /// well double-counts it and shaves a session off the plan every time something is logged.
    /// </summary>
    private static async Task<Dictionary<Guid, double>> LoggedBeforeAsync(
        RoadmapDbContext db, Guid roadmapId, DateOnly from) =>
        await db.WorkLogs.AsNoTracking().Where(w => w.RoadmapId == roadmapId && w.Date < from)
            .GroupBy(w => w.NodeId).Select(g => new { g.Key, Total = g.Sum(w => w.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Total);

    /// <summary>
    /// Relax days are stored on the sprint as a JSON array of "yyyy-MM-dd" strings.
    /// </summary>
    private static HashSet<string> ParseRelaxDays(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return JsonSerializer.Deserialize<HashSet<string>>(json) ?? []; } catch { return []; }
    }

    /// <summary>
    /// The last day each closed item still occupies the schedule: the day it was closed, extended
    /// to its last logged work day when that came later.
    ///
    /// Stops and pauses are recorded alongside completions because the sprint's commitment needs
    /// to know when an item left the queue, not only that it did — see <c>stopsClose</c> on
    /// <see cref="ComputeSprintPlan"/>. The daily schedule loads the same map and simply never
    /// asks about those two.
    /// </summary>
    private static async Task<Dictionary<Guid, DateOnly>> LoadCompletionBoundariesAsync(RoadmapDbContext db, Guid roadmapId)
    {
        var closing = new[] { ActionItemStatus.Completed, ActionItemStatus.Stopped, ActionItemStatus.Paused };
        var closures = await db.StatusChanges.AsNoTracking()
            .Where(s => s.RoadmapId == roadmapId && closing.Contains(s.NewStatus))
            .Select(s => new { s.NodeId, s.NewStatus, s.ChangedAt }).ToListAsync();
        // Only the status an item actually holds now counts: something stopped and then restarted
        // is open again, and its old stop day must not keep holding sessions.
        var current = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId)
            .Select(n => new { n.Id, n.Status }).ToDictionaryAsync(n => n.Id, n => n.Status);
        var boundaries = closures
            .Where(c => current.TryGetValue(c.NodeId, out var st) && st == c.NewStatus)
            .GroupBy(s => s.NodeId)
            .ToDictionary(g => g.Key, g => AppClock.ToLocalDate(g.Max(x => x.ChangedAt)));

        var lastLogged = await db.WorkLogs.AsNoTracking().Where(w => w.RoadmapId == roadmapId)
            .GroupBy(w => w.NodeId).Select(g => new { g.Key, Last = g.Max(w => w.Date) }).ToListAsync();
        foreach (var l in lastLogged)
            if (boundaries.TryGetValue(l.Key, out var b) && l.Last > b) boundaries[l.Key] = l.Last;

        return boundaries;
    }

    /// <summary>
    /// Bring a frozen commitment's <b>queue blocks</b> up to date with the order they are in now,
    /// returning the reseated snapshot, or null when nothing moved.
    ///
    /// The commitment is otherwise frozen on purpose, and everything that makes it a commitment
    /// stays frozen here: rates, schedule templates, item sizes, relax days and the window. Two
    /// things are allowed through, because both change which item a queue is pointing at, and a
    /// Performance tab that plans a different item from the one the day view schedules is just
    /// wrong:
    ///
    /// <list type="bullet">
    ///   <item>the order of a queue block's items,</item>
    ///   <item>its membership — an item queued mid-sprint is a real new obligation.</item>
    /// </list>
    ///
    /// <b>Status is never followed.</b> The frozen status is what the item was on the sprint's
    /// first morning, and that is the whole point of it. Stopping an item does not refund what it
    /// was on the hook for — the sprint had already promised those points before it began, and a
    /// commitment you can cancel by stopping the item is not a commitment. Completing one must not
    /// erase the obligation at the moment it was met either. The day view is a different question
    /// and answers it from live status, so a stopped item still hands its sessions to the next in
    /// the queue there.
    ///
    /// Pool blocks are left alone as well — a pool's sessions belong to the block, not to any one
    /// item, so activating something inside it was never meant to move what was promised.
    /// </summary>
    private static PlanSnapshot? ReseatQueues(PlanSnapshot snap, List<RoadmapNode> allNodes,
        List<ScheduleBlock> blocks)
    {
        var live = allNodes.ToDictionary(n => n.Id);
        var liveBlocks = blocks.ToDictionary(b => b.Id);
        // Only queue blocks the commitment already knows about; a block created mid-sprint brings
        // obligations the sprint never opened with.
        var queues = snap.Blocks.Select(b => b.Id)
            .Where(id => liveBlocks.TryGetValue(id, out var lb) && lb.Mode == ScheduleBlockMode.Queue)
            .ToHashSet();
        var changed = false;

        var newBlocks = snap.Blocks.Select(b =>
        {
            if (!queues.Contains(b.Id)) return b;
            var ids = liveBlocks[b.Id].Items.Where(i => i.IsActionable)
                .OrderBy(i => i.BlockSortOrder).Select(i => i.Id).ToList();
            if (ids.SequenceEqual(b.ItemIds)) return b;
            changed = true;
            return b with { ItemIds = ids };
        }).ToList();

        var newNodes = snap.Nodes.Select(n =>
        {
            if (!live.TryGetValue(n.Id, out var cur)) return n;            // deleted since
            var inQueue = queues.Contains(cur.ScheduleBlockId ?? Guid.Empty)
                       || queues.Contains(n.BlockId ?? Guid.Empty);
            if (!inQueue) return n;
            if (cur.ScheduleBlockId == n.BlockId && cur.BlockSortOrder == n.BlockSortOrder) return n;
            changed = true;
            return n with { BlockId = cur.ScheduleBlockId, BlockSortOrder = cur.BlockSortOrder };
        }).ToList();

        // An item queued into one of those blocks after the sprint began has no frozen inputs to
        // keep, so it joins on its current ones.
        var have = newNodes.Select(n => n.Id).ToHashSet();
        foreach (var b in newBlocks.Where(b => queues.Contains(b.Id)))
            foreach (var id in b.ItemIds)
            {
                if (!have.Add(id) || !live.TryGetValue(id, out var cur)) continue;
                newNodes.Add(new SnapshotNode(cur.Id, cur.TotalSize, cur.UnitsPerHour, cur.PointsPerUnit,
                    cur.ScheduleTemplate, cur.ScheduleBlockId, cur.BlockSortOrder, cur.SortOrder,
                    // Joining late, it has no frozen status to keep; it takes on the obligation as
                    // an open item, whatever it has since become.
                    cur.Status is ActionItemStatus.Completed or ActionItemStatus.Stopped
                        or ActionItemStatus.Paused ? ActionItemStatus.Active : cur.Status,
                    cur.IsActiveInBlock));
                changed = true;
            }

        return changed ? snap with { Blocks = newBlocks, Nodes = newNodes } : null;
    }

    /// <summary>
    /// Rebuild the still-provisional half of every running (and not-yet-reached) sprint's plan.
    ///
    /// Days before today are frozen history and are never rewritten — a session you were
    /// planned to do and skipped stays on the record. Today onward is recomputed from the
    /// items' current state: sizes, all work logged so far, completions, and queue order. So
    /// finishing an item early hands its remaining sessions to whatever queues behind it, and
    /// growing an item's size pushes the followers back. Sprints that have already ended have
    /// no re-plannable days left and are skipped.
    ///
    /// Call after any write that can change what is planned; it is a no-op when nothing moved.
    /// </summary>
    internal static async Task ReplanStartedSprintsAsync(RoadmapDbContext db, Guid roadmapId)
    {
        var today = AppClock.Today();
        var sprints = await db.Sprints.AsNoTracking()
            .Where(s => s.RoadmapId == roadmapId && s.IsStarted && s.EndDate >= today).ToListAsync();
        if (sprints.Count == 0) return;

        var allNodes = await db.Nodes.AsNoTracking().Where(n => n.RoadmapId == roadmapId)
            .OrderBy(n => n.SortOrder).ToListAsync();
        var blocks = await db.ScheduleBlocks.AsNoTracking().Include(sb => sb.Items)
            .Where(sb => sb.RoadmapId == roadmapId).ToListAsync();
        var boundaries = await LoadCompletionBoundariesAsync(db, roadmapId);

        foreach (var sprint in sprints)
        {
            // Sprints started before commitments existed get theirs captured on the first write.
            var snap = await GetOrCapturePlanInputsAsync(db, sprint, persist: true);

            // Keep the commitment's queues on the live order too, so Performance plans the same
            // item the day view does — and its relax days on the sprint's, so the days declared
            // off while it ran stay off once it has ended and is read from the snapshot alone.
            if (snap is not null)
            {
                var updated = ReseatQueues(snap, allNodes, blocks) ?? snap;
                var relax = ParseRelaxDays(sprint.RelaxDays);
                if (!relax.SetEquals(updated.RelaxDays))
                    updated = updated with { RelaxDays = relax.Order().ToList() };
                if (!ReferenceEquals(updated, snap))
                {
                    var tracked = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprint.Id);
                    if (tracked is not null) tracked.PlanInputs = JsonSerializer.Serialize(updated);
                }
            }

            var from = today > sprint.StartDate ? today : sprint.StartDate;

            var stale = await db.SprintPlanEntries
                .Where(p => p.SprintId == sprint.Id && p.Date >= from).ToListAsync();
            db.SprintPlanEntries.RemoveRange(stale);

            var dates = new List<DateOnly>();
            for (var d = from; d <= sprint.EndDate; d = d.AddDays(1)) dates.Add(d);
            if (dates.Count == 0) continue;

            var computed = ComputeSprintPlan(allNodes, blocks, dates,
                await LoggedBeforeAsync(db, roadmapId, from),
                ParseRelaxDays(sprint.RelaxDays), boundaries);

            db.SprintPlanEntries.AddRange(computed.Select(c => new SprintPlanEntry
            {
                Id = Guid.NewGuid(), SprintId = sprint.Id, NodeId = c.NodeId, BlockId = c.BlockId,
                CategoryId = null, Date = c.Date, StartMinute = c.StartMinute,
                DurationMinutes = c.DurationMinutes, PlannedUnits = c.PlannedUnits
            }));
        }

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Project which item in a block queue should play on a target date.
    /// Walks from baseDate forward, consuming sessions for each item until we reach targetDate.
    /// </summary>
    private static RoadmapNode? ProjectBlockQueueToDate(List<RoadmapNode> queue, TemplateData blockTmpl,
        DateOnly targetDate, DateOnly baseDate, Dictionary<Guid, HashSet<DateOnly>> workLogDates,
        Dictionary<Guid, DateOnly> completionDates, DateOnly today)
    {
        if (queue.Count == 0) return null;
        var itemSessions = new List<(RoadmapNode Node, int SessionsNeeded)>();
        foreach (var item in queue)
        {
            // Completed items keep their slot; they're advanced past by completion date, not sessions.
            if (item.Status == ActionItemStatus.Completed)
            { itemSessions.Add((item, 0)); continue; }
            if (!item.TotalSize.HasValue || !item.UnitsPerHour.HasValue || item.UnitsPerHour.Value == 0)
            { itemSessions.Add((item, int.MaxValue)); continue; }
            var dur = blockTmpl.DurationMinutes;
            var unitsPerSession = (dur / 60.0) * item.UnitsPerHour.Value;
            // Use total sessions (not remaining) — past sessions are tracked via work log dates below
            var sessionsNeeded = unitsPerSession > 0 ? (int)Math.Ceiling(item.TotalSize.Value / unitsPerSession) : 0;
            if (sessionsNeeded <= 0) continue;
            itemSessions.Add((item, sessionsNeeded));
        }
        if (itemSessions.Count == 0) return null;
        int queueIdx = 0; int sessionsConsumed = 0;
        var maxDate = baseDate.AddDays(365);
        for (var d = baseDate; d <= maxDate && d <= targetDate.AddDays(1); d = d.AddDays(1))
        {
            if (!blockTmpl.Days.Contains((int)d.DayOfWeek)) continue;
            // Advance past completed items only once we're strictly past their completion boundary,
            // so the completion day and earlier still show the completed task — the next task in the
            // queue only takes over the following scheduled day.
            while (queueIdx < itemSessions.Count
                   && itemSessions[queueIdx].Node.Status == ActionItemStatus.Completed
                   && d > CompletionBoundary(itemSessions[queueIdx].Node, completionDates, workLogDates, baseDate))
            { queueIdx++; sessionsConsumed = 0; }
            if (queueIdx >= itemSessions.Count) return null;
            if (d == targetDate) return itemSessions[queueIdx].Node;
            var current = itemSessions[queueIdx].Node;
            if (current.Status == ActionItemStatus.Completed) continue; // handled by the while-loop above
            // For past days: only consume a session if work was actually logged on that day.
            // For today and future days: assume work will happen (optimistic calendar projection).
            bool workedThisDay = d >= today || (workLogDates.TryGetValue(current.Id, out var dates) && dates.Contains(d));
            if (workedThisDay)
            {
                sessionsConsumed++;
                if (sessionsConsumed >= itemSessions[queueIdx].SessionsNeeded)
                { queueIdx++; sessionsConsumed = 0; }
            }
        }
        return queueIdx < itemSessions.Count ? itemSessions[queueIdx].Node : null;
    }

    /// <summary>
    /// The last day a completed task should still occupy the schedule: its completion date,
    /// extended to its last logged work day if that came later. The queue advances to the next
    /// task on the first scheduled day AFTER this boundary.
    /// </summary>
    private static DateOnly CompletionBoundary(RoadmapNode n, Dictionary<Guid, DateOnly> completionDates,
        Dictionary<Guid, HashSet<DateOnly>> workLogDates, DateOnly baseDate)
    {
        DateOnly? boundary = null;
        if (completionDates.TryGetValue(n.Id, out var c)) boundary = c;
        if (workLogDates.TryGetValue(n.Id, out var logs) && logs.Count > 0)
        { var last = logs.Max(); if (boundary is null || last > boundary) boundary = last; }
        // No completion record and no logs: fall back to pre-start so it's advanced immediately.
        return boundary ?? baseDate.AddDays(-1);
    }

    internal static async Task ActivateNextInQueue(RoadmapDbContext db, RoadmapNode completedNode)
    {
        // Check block queue first
        if (completedNode.ScheduleBlockId.HasValue)
        {
            // Nothing queues behind anything in a pool block — every active item is already in
            // play — so finishing one there hands the slot to no one in particular.
            var mode = await db.ScheduleBlocks.AsNoTracking()
                .Where(b => b.Id == completedNode.ScheduleBlockId).Select(b => b.Mode).FirstOrDefaultAsync();
            if (mode == ScheduleBlockMode.Pool) return;

            var blockSiblings = await db.Nodes.Where(n => n.ScheduleBlockId == completedNode.ScheduleBlockId && n.IsActionable && n.Id != completedNode.Id
                && n.Status != ActionItemStatus.Completed && n.Status != ActionItemStatus.Stopped).OrderBy(n => n.BlockSortOrder).ToListAsync();
            var next = blockSiblings.FirstOrDefault(n => n.BlockSortOrder > completedNode.BlockSortOrder) ?? blockSiblings.FirstOrDefault();
            if (next != null && next.Status == ActionItemStatus.NotStarted)
            {
                var old = next.Status; next.Status = ActionItemStatus.Active;
                db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = next.RoadmapId, NodeId = next.Id, OldStatus = old, NewStatus = ActionItemStatus.Active, Trigger = "auto_queue" });
            }
            return;
        }
        // Fallback: parent-based siblings (legacy)
        if (completedNode.ParentId is null) return;
        var siblings = await db.Nodes.Where(n => n.ParentId == completedNode.ParentId && n.IsActionable && n.Id != completedNode.Id
            && n.Status != ActionItemStatus.Completed && n.Status != ActionItemStatus.Stopped).OrderBy(n => n.SortOrder).ToListAsync();
        var nextSib = siblings.FirstOrDefault(n => n.SortOrder > completedNode.SortOrder) ?? siblings.FirstOrDefault();
        if (nextSib != null && nextSib.Status == ActionItemStatus.NotStarted)
        {
            var old = nextSib.Status; nextSib.Status = ActionItemStatus.Active;
            db.StatusChanges.Add(new StatusChange { Id = Guid.NewGuid(), RoadmapId = nextSib.RoadmapId, NodeId = nextSib.Id, OldStatus = old, NewStatus = ActionItemStatus.Active, Trigger = "auto_queue" });
        }
    }

    private static List<NodeDto> BuildTree(List<RoadmapNode> all, List<NodeCategoryLink> links, Dictionary<Guid, RoadmapNode> lk, Guid? pid) =>
        all.Where(n => n.ParentId == pid).OrderBy(n => n.SortOrder).Select(n => {
            var cl = links.Where(l => l.NodeId == n.Id).Select(l => new CategoryLinkDto(l.Id, l.CategoryId, lk.TryGetValue(l.CategoryId, out var c) ? c.Title : "?")).ToList();
            return new NodeDto(n.Id, n.ParentId, n.Title, n.IsActionable, n.Status.ToString(), n.Unit, n.TotalSize, n.UnitsPerHour, n.PointsPerUnit, n.ScheduleTemplate, n.SortOrder, n.ScheduleBlockId, n.BlockSortOrder, cl, BuildTree(all, links, lk, n.Id), n.IsChecklist);
        }).ToList();


    private static string BuildPath(RoadmapNode n, Dictionary<Guid, RoadmapNode> lk)
    { var p = new List<string>(); var c = n; while (c != null) { p.Add(c.Title); c = c.ParentId.HasValue && lk.TryGetValue(c.ParentId.Value, out var pr) ? pr : null; } p.Reverse(); return string.Join(" / ", p); }

    private static async Task<HashSet<Guid>> GetDescendantIds(RoadmapDbContext db, Guid rid, Guid nid)
    { var all = await db.Nodes.Where(n => n.RoadmapId == rid).Select(n => new { n.Id, n.ParentId }).ToListAsync();
        var d = new HashSet<Guid>(); var q = new Queue<Guid>(); q.Enqueue(nid);
        while (q.Count > 0) { var c = q.Dequeue(); foreach (var ch in all.Where(n => n.ParentId == c)) { d.Add(ch.Id); q.Enqueue(ch.Id); } } return d; }
}
