// ************************************************************************************************
// DemoDataSeeder — imports prototype fixtures into the database used by Rodda's normal workflows.
// Program invokes it through --seed-demo in Development; regular startup does not read the fixtures.
// ************************************************************************************************

using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Data.Contexts;
using Data.Entities;
using Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Presentation.DemoData;

internal static class DemoDataSeeder
{
    // ********************************************************************************************
    // Demo identity and fixture settings
    // ********************************************************************************************
    // CommunityController uses these identifiers to show the imported contacts only to the demo viewer.
    internal const string ViewerId = "rodda-demo-viewer";
    internal const string ContactPrefix = "rodda-demo-contact-";
    private const string ViewerEmail = "demo@rodda.example";
    private const string ViewerAvatarUrl = "/images/default-profile.svg";
    private const string MissingViewerAvatarUrl = "/uploads/profiles/f3344eef-2f9f-4da5-a0d5-ed4aebce5e0f_p1130897-150x200 (1).jpg";
    private const string ViewerClaimType = "rodda:demo-viewer";
    private const string ViewerClaimValue = "true";
    private const string EventTimezone = "Europe/Stockholm";
    private static readonly JsonSerializerOptions FixtureOptions = new(JsonSerializerDefaults.Web);

    // ********************************************************************************************
    // Import workflow
    // ********************************************************************************************
    internal static async Task SeedAsync(IServiceProvider services, string directory)
    {
        // Read both fixtures before touching the database so missing input cannot start a partial import.
        var fixtureEvents = await ReadAsync<DemoEvent[]>(directory, "events.json");
        var contacts = await ReadAsync<DemoContact[]>(directory, "community.json");
        var sources = fixtureEvents.Select(fixture => (Fixture: fixture, Date: EventDate(fixture)))
            .OrderBy(source => source.Date).ToArray();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(EventTimezone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var nextUpcoming = today.AddDays(1);

        AppDbContext db = services.GetRequiredService<AppDbContext>();
        var identities = services.GetRequiredService<UserManager<UserEntity>>();
        await db.Database.MigrateAsync();

        // Save identities and their event records together so a failed import leaves no partial demo data.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

        // ****************************************************************************************
        // Demo sign-in and community contacts
        // ****************************************************************************************
        // Keep a pre-existing demo login and its password; the persisted marker survives email changes.
        var viewer = await identities.FindByIdAsync(ViewerId);
        if (viewer is null)
        {
            var adoptedId = await GetAdoptedViewerIds(db).SingleOrDefaultAsync();
            if (adoptedId is not null)
                viewer = await identities.FindByIdAsync(adoptedId);
            else if (await identities.FindByEmailAsync(ViewerEmail) is { } existingViewer)
            {
                var result = await identities.AddClaimAsync(existingViewer, new Claim(ViewerClaimType, ViewerClaimValue));
                if (!result.Succeeded)
                    throw new InvalidOperationException($"Could not reuse the demo account: {string.Join("; ", result.Errors.Select(error => error.Description))}");
                viewer = existingViewer;
            }
        }

        var viewerId = viewer?.Id ?? ViewerId;
        string? password = null;
        if (viewer is null)
        {
            password = $"{Convert.ToHexString(RandomNumberGenerator.GetBytes(12))}a1";
            await CreateUserAsync(identities, viewerId, "Demo User", ViewerEmail, password, ViewerAvatarUrl);
        }
        // Backfill only blank or known missing URLs; a different upload may exist on another server.
        else if (string.IsNullOrWhiteSpace(viewer.ProfileImageUrl) ||
                 Uri.UnescapeDataString(viewer.ProfileImageUrl) == MissingViewerAvatarUrl)
        {
            viewer.ProfileImageUrl = ViewerAvatarUrl;
            var result = await identities.UpdateAsync(viewer);
            if (!result.Succeeded)
                throw new InvalidOperationException($"Could not set the demo avatar: {string.Join("; ", result.Errors.Select(error => error.Description))}");
        }

        foreach (var contact in contacts)
            await CreateUserAsync(identities, ContactPrefix + contact.Id, contact.Name);

        // ****************************************************************************************
        // Events and related records
        // ****************************************************************************************
        // Stable IDs let reruns recognize previously imported events without overwriting local edits.
        var eventIds = sources.Select(source => StableId("event", source.Fixture.Id)).ToArray();
        var existingEvents = await db.Events.Where(eventEntity => eventIds.Contains(eventEntity.Id))
            .Select(eventEntity => eventEntity.Id).ToListAsync();
        var people = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["You"] = viewerId };
        var added = 0;
        foreach (var (fixture, date) in sources)
        {
            // Rebase upcoming fixtures once on import so Home still has to-dos after the prototype dates pass.
            var actualDate = fixture.TimeScope == "upcoming" ? nextUpcoming : date;
            if (fixture.TimeScope == "upcoming")
                nextUpcoming = nextUpcoming.AddDays(1);

            var eventId = StableId("event", fixture.Id);
            if (existingEvents.Contains(eventId))
                continue;

            var ownerId = await PersonAsync(fixture.Creator);
            var slug = $"demo-{fixture.Id}";
            // Avoid collisions with existing URLs without changing the event's stable database ID.
            for (var suffix = 2; await db.Events.AnyAsync(existingEvent => existingEvent.Slug == slug); suffix++)
                slug = $"demo-{fixture.Id}-{suffix}";

            var hero = Path.GetFileName(fixture.Hero);
            var eventEntity = new EventEntity
            {
                Id = eventId,
                Slug = slug,
                Title = fixture.Title,
                CreatedAt = fixture.CreatedAtIso.UtcDateTime,
                CreatedByUserId = ownerId,
                CoverImageUrl = string.IsNullOrEmpty(hero) ? null : $"/images/{hero}",
                Description = fixture.Description,
                StartAt = AtLocalTime(actualDate, ParseTime(fixture.EventTime24 ?? fixture.Time), zone),
                Timezone = EventTimezone,
                LocationName = fixture.LocationName,
                LocationStreet = fixture.LocationAddress,
                JoinMode = fixture.JoinEnabled == false ? JoinMode.Disabled : JoinMode.Open,
                ChatEnabled = fixture.ChatMessages is { Length: > 0 },
                ItemsTasksEnabled = fixture.ItemsTasksEnabled ?? false,
                AllowGuestBringItems = fixture.AllowGuestBringItems ?? false,
                AllowGuestTasks = fixture.AllowGuestTasks ?? false,
                PaymentMethod = fixture.PaymentMethod,
                PaymentNumber = fixture.PaymentNumber,
                PaymentName = fixture.PaymentName,
                PaymentAmount = fixture.AmountKr is null ? null : decimal.Parse(fixture.AmountKr, CultureInfo.InvariantCulture),
            };

            // Ownership and attendance drive access to private events through Rodda's normal workflow.
            eventEntity.Roles.Add(new EventRoleEntity { Role = EventRoleType.Owner, UserId = ownerId, CreatedAt = eventEntity.CreatedAt });
            if (ownerId != viewerId && fixture.MyEventsRole == "Co-owner")
                eventEntity.Roles.Add(new EventRoleEntity { Role = EventRoleType.CoOwner, UserId = viewerId, CreatedAt = eventEntity.CreatedAt });

            foreach (var guest in fixture.Guests ?? [])
            {
                // Fixture suffixes ("Sarah +1") count extra guests; Rodda stores the full party size.
                var parts = guest.Split(" +", 2);
                var guestCount = parts.Length == 1 ? 1 : 1 + int.Parse(parts[1], CultureInfo.InvariantCulture);
                eventEntity.Attendances.Add(new EventAttendanceEntity
                {
                    UserId = await PersonAsync(parts[0]), Status = AttendanceStatus.Accepted,
                    GuestCount = guestCount, RespondedAt = eventEntity.CreatedAt,
                });
            }

            // Pending attendance gives the viewer access to other private events without inventing RSVPs.
            if (!eventEntity.Roles.Any(role => role.UserId == viewerId) &&
                !eventEntity.Attendances.Any(attendance => attendance.UserId == viewerId))
                eventEntity.Attendances.Add(new EventAttendanceEntity
                {
                    UserId = viewerId, Status = AttendanceStatus.Pending, RespondedAt = eventEntity.CreatedAt,
                });

            // Contributions keep their original values so the usual unclaim workflow can restore them.
            foreach (var row in fixture.BringItems ?? [])
            {
                var mode = ParseSignupMode(row.Signup);
                var slots = await SlotsAsync(row);
                var item = new EventItemEntity
                {
                    Title = row.Title, OriginalTitle = row.Title,
                    Amount = EmptyToNull(row.Amount), OriginalAmount = EmptyToNull(row.Amount),
                    PeopleNeeded = slots.Count, OriginalPeopleNeeded = slots.Count,
                    SignupMode = mode, OriginalSignupMode = mode,
                    CreatedByUserId = row.AddedByMe ? viewerId : ownerId,
                    CreatedAt = eventEntity.CreatedAt, SortOrder = eventEntity.Items.Count,
                };
                foreach (var slot in slots)
                    item.Assignments.Add(new EventItemAssignmentEntity
                    {
                        AssigneeType = slot.Type, UserId = slot.UserId, PlaceholderLabel = slot.Label,
                        CreatedAt = eventEntity.CreatedAt,
                    });
                eventEntity.Items.Add(item);
            }

            foreach (var row in fixture.GuestTasks ?? [])
            {
                var mode = ParseSignupMode(row.Signup);
                var slots = await SlotsAsync(row);
                var time = EmptyToNull(row.TaskTime);
                var location = EmptyToNull(row.TaskLocation);
                var task = new EventTaskEntity
                {
                    Title = row.Title, OriginalTitle = row.Title,
                    TaskTime = time, OriginalTaskTime = time,
                    TaskLocation = location, OriginalTaskLocation = location,
                    PeopleNeeded = slots.Count, OriginalPeopleNeeded = slots.Count,
                    SignupMode = mode, OriginalSignupMode = mode,
                    CreatedByUserId = row.AddedByMe ? viewerId : ownerId,
                    CreatedAt = eventEntity.CreatedAt, SortOrder = eventEntity.Tasks.Count,
                };
                foreach (var slot in slots)
                    task.Assignments.Add(new EventTaskAssignmentEntity
                    {
                        AssigneeType = slot.Type, UserId = slot.UserId, PlaceholderLabel = slot.Label,
                        CreatedAt = eventEntity.CreatedAt,
                    });
                eventEntity.Tasks.Add(task);
            }

            // The chat fixture has times but no dates; place the conversation on the day before the event.
            foreach (var message in fixture.ChatMessages ?? [])
                eventEntity.ChatMessages.Add(new EventChatEntity
                {
                    AuthorUserId = await PersonAsync(message.Author), Body = message.Text,
                    CreatedAt = AtLocalTime(actualDate.AddDays(-1), ParseTime(message.Time), zone).UtcDateTime,
                });

            db.Events.Add(eventEntity);
            added++;
        }

        // Report newly generated credentials only after the account and its events are committed.
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Console.WriteLine($"Demo data ready: {added} events added, {existingEvents.Count} already present, {contacts.Length} community contacts.");
        var signInEmail = viewer?.Email ?? ViewerEmail;
        if (password is not null)
            Console.WriteLine($"Demo sign-in: {signInEmail} / {password}");
        else
            Console.WriteLine($"Demo sign-in: {signInEmail} (password unchanged).");

        // ****************************************************************************************
        // Resolve people and signup slots within this import
        // ****************************************************************************************
        // Reuse a single identity for the same name across ownership, attendance, assignments, and chat.
        async Task<string> PersonAsync(string name)
        {
            if (people.TryGetValue(name, out var personId))
                return personId;

            personId = $"rodda-demo-person-{StableId("person", name.ToUpperInvariant())}";
            await CreateUserAsync(identities, personId, name);
            people.Add(name, personId);
            return personId;
        }

        // The prototype uses display tags; Rodda needs real assignees or open slots for signups.
        async Task<List<DemoSlot>> SlotsAsync(DemoContribution row)
        {
            var slots = new List<DemoSlot>();
            foreach (var tag in row.Tags ?? [])
            {
                if (tag.Text.Equals("EVERYONE", StringComparison.OrdinalIgnoreCase))
                    slots.Add(new(AssigneeType.Everyone));
                else if (tag.Tone == "muted")
                    slots.Add(new(AssigneeType.OpenSlot, Label: tag.Text));
                else
                    slots.Add(new(AssigneeType.User, UserId: await PersonAsync(tag.Text)));
            }
            if (slots.Count == 0)
                slots.Add(new(AssigneeType.OpenSlot, Label: "PERSON 1"));
            return slots;
        }
    }

    // ********************************************************************************************
    // Identity and fixture helpers
    // ********************************************************************************************
    // Read the stored marker so the adopted login works without refreshing its sign-in cookie.
    internal static IQueryable<string> GetAdoptedViewerIds(AppDbContext db) =>
        db.UserClaims.Where(claim => claim.ClaimType == ViewerClaimType && claim.ClaimValue == ViewerClaimValue)
            .Select(claim => claim.UserId);

    // Use Identity APIs so accounts get the same normalization and password hashing as regular sign-ups.
    private static async Task CreateUserAsync(
        UserManager<UserEntity> identities, string userId, string name, string? email = null,
        string? password = null, string? profileImageUrl = null)
    {
        if (await identities.FindByIdAsync(userId) is not null)
            return;

        email ??= $"{userId}@rodda.example";
        var user = new UserEntity
        {
            Id = userId, DisplayName = name, UserName = email, Email = email, EmailConfirmed = true,
            ProfileImageUrl = profileImageUrl,
        };
        var result = password is null ? await identities.CreateAsync(user) : await identities.CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException($"Could not create demo user {name}: {string.Join("; ", result.Errors.Select(error => error.Description))}");
    }

    // Keep fixture parsing separate from storage so the prototype JSON does not dictate the database model.
    private static async Task<T> ReadAsync<T>(string directory, string file)
    {
        await using var input = File.OpenRead(Path.Combine(directory, file));
        return await JsonSerializer.DeserializeAsync<T>(input, FixtureOptions)
            ?? throw new InvalidDataException($"Missing demo records in {file}.");
    }

    // Include the record kind so an event and a person with the same fixture key get different IDs.
    private static string StableId(string kind, string key) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"rodda-demo/{kind}/{key}")).AsSpan(0, 16)).ToString();

    // ********************************************************************************************
    // Normalize prototype dates and display values
    // ********************************************************************************************
    // Some fixtures only have a display date, so prefer ISO and fall back to the date line.
    private static DateOnly EventDate(DemoEvent fixture) =>
        fixture.EventDateIso is { } iso
            ? DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateOnly.ParseExact(fixture.DateLine.Split(' ', 2)[1], "d MMMM yyyy", CultureInfo.InvariantCulture);

    // Accept both prototype time formats, such as 17.00 and 17:00.
    private static TimeOnly ParseTime(string value) =>
        TimeOnly.ParseExact(value.Replace('.', ':'), "H:mm", CultureInfo.InvariantCulture);

    // Use the offset for the event date so rebased dates follow the event's time zone and daylight saving.
    private static DateTimeOffset AtLocalTime(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static SignupMode ParseSignupMode(string? mode) =>
        Enum.TryParse<SignupMode>(mode, ignoreCase: true, out var parsed) ? parsed : SignupMode.Available;

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // ********************************************************************************************
    // Fixture shapes and intermediate signup slots
    // ********************************************************************************************
    private sealed record DemoContact(string Id, string Name);
    private sealed record DemoTag(string Text, string Tone);
    private sealed record DemoSlot(AssigneeType Type, string? UserId = null, string? Label = null);
    private sealed record DemoContribution(
        string Title, string? Amount, string? TaskTime, string? TaskLocation,
        string? Signup, bool AddedByMe, DemoTag[]? Tags);
    private sealed record DemoMessage(string Author, string Text, string Time);
    private sealed record DemoEvent(
        string Id, string Title, string Creator, DateTimeOffset CreatedAtIso, string? Hero,
        string? EventDateIso, string? EventTime24, string DateLine, string Time, string TimeScope,
        string? LocationName, string? LocationAddress, string? Description, bool? JoinEnabled,
        bool? ItemsTasksEnabled, bool? AllowGuestBringItems, bool? AllowGuestTasks,
        string? PaymentMethod, string? PaymentNumber, string? PaymentName, string? AmountKr,
        string? MyEventsRole, string[]? Guests, DemoMessage[]? ChatMessages,
        DemoContribution[]? BringItems, DemoContribution[]? GuestTasks);
}
