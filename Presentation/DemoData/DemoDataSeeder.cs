using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Data.Contexts;
using Data.Entities;
using Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Presentation.DemoData;

// Imports the prototype fixtures as real Rodda records so existing event and to-do workflows can use them.
internal static class DemoDataSeeder
{
    internal const string ViewerId = "rodda-demo-viewer";
    internal const string ContactPrefix = "rodda-demo-contact-";
    private const string ViewerEmail = "demo@rodda.example";
    private const string EventTimezone = "Europe/Stockholm";
    private static readonly JsonSerializerOptions FixtureOptions = new(JsonSerializerDefaults.Web);

    internal static async Task SeedAsync(IServiceProvider services, string directory)
    {
        var fixtureEvents = await ReadAsync<DemoEvent[]>(directory, "events.json");
        var contacts = await ReadAsync<DemoContact[]>(directory, "community.json");
        var sources = fixtureEvents.Select(e => (Fixture: e, Date: EventDate(e))).OrderBy(x => x.Date).ToArray();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(EventTimezone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var nextUpcoming = today.AddDays(1);

        var db = services.GetRequiredService<AppDbContext>();
        var identities = services.GetRequiredService<UserManager<UserEntity>>();
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

        // Only the demo viewer can sign in. Existing demo accounts and edited events are left alone.
        string? password = null;
        if (await identities.FindByIdAsync(ViewerId) is null)
        {
            password = $"{Convert.ToHexString(RandomNumberGenerator.GetBytes(12))}a1";
            await CreateUserAsync(identities, ViewerId, "Demo User", ViewerEmail, password);
        }

        foreach (var contact in contacts)
            await CreateUserAsync(identities, ContactPrefix + contact.Id, contact.Name);

        var eventIds = sources.Select(x => StableId("event", x.Fixture.Id)).ToArray();
        var existingEvents = await db.Events.Where(e => eventIds.Contains(e.Id)).Select(e => e.Id).ToListAsync();
        var people = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["You"] = ViewerId };
        var added = 0;
        foreach (var (fixture, date) in sources)
        {
            // Rebase upcoming fixtures once on import so Home still has to-dos after the prototype dates pass.
            var actualDate = fixture.TimeScope == "upcoming" ? nextUpcoming : date;
            if (fixture.TimeScope == "upcoming")
                nextUpcoming = nextUpcoming.AddDays(1);

            var id = StableId("event", fixture.Id);
            if (existingEvents.Contains(id))
                continue;

            var ownerId = await PersonAsync(fixture.Creator);
            var slug = $"demo-{fixture.Id}";
            for (var suffix = 2; await db.Events.AnyAsync(e => e.Slug == slug); suffix++)
                slug = $"demo-{fixture.Id}-{suffix}";

            var hero = Path.GetFileName(fixture.Hero);
            var ev = new EventEntity
            {
                Id = id,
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
            ev.Roles.Add(new EventRoleEntity { Role = EventRoleType.Owner, UserId = ownerId, CreatedAt = ev.CreatedAt });
            if (ownerId != ViewerId && fixture.MyEventsRole == "Co-owner")
                ev.Roles.Add(new EventRoleEntity { Role = EventRoleType.CoOwner, UserId = ViewerId, CreatedAt = ev.CreatedAt });

            foreach (var guest in fixture.Guests ?? [])
            {
                // Fixture suffixes ("Sarah +1") count extra guests; Rodda stores the full party size.
                var parts = guest.Split(" +", 2);
                var guestCount = parts.Length == 1 ? 1 : 1 + int.Parse(parts[1], CultureInfo.InvariantCulture);
                ev.Attendances.Add(new EventAttendanceEntity
                {
                    UserId = await PersonAsync(parts[0]), Status = AttendanceStatus.Accepted,
                    GuestCount = guestCount, RespondedAt = ev.CreatedAt,
                });
            }

            // Pending attendance gives the viewer access to other private events without inventing RSVPs.
            if (!ev.Roles.Any(r => r.UserId == ViewerId) && !ev.Attendances.Any(a => a.UserId == ViewerId))
                ev.Attendances.Add(new EventAttendanceEntity
                {
                    UserId = ViewerId, Status = AttendanceStatus.Pending, RespondedAt = ev.CreatedAt,
                });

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
                    CreatedByUserId = row.AddedByMe ? ViewerId : ownerId,
                    CreatedAt = ev.CreatedAt, SortOrder = ev.Items.Count,
                };
                foreach (var slot in slots)
                    item.Assignments.Add(new EventItemAssignmentEntity
                    {
                        AssigneeType = slot.Type, UserId = slot.UserId, PlaceholderLabel = slot.Label,
                        CreatedAt = ev.CreatedAt,
                    });
                ev.Items.Add(item);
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
                    CreatedByUserId = row.AddedByMe ? ViewerId : ownerId,
                    CreatedAt = ev.CreatedAt, SortOrder = ev.Tasks.Count,
                };
                foreach (var slot in slots)
                    task.Assignments.Add(new EventTaskAssignmentEntity
                    {
                        AssigneeType = slot.Type, UserId = slot.UserId, PlaceholderLabel = slot.Label,
                        CreatedAt = ev.CreatedAt,
                    });
                ev.Tasks.Add(task);
            }

            foreach (var message in fixture.ChatMessages ?? [])
                ev.ChatMessages.Add(new EventChatEntity
                {
                    AuthorUserId = await PersonAsync(message.Author), Body = message.Text,
                    CreatedAt = AtLocalTime(actualDate.AddDays(-1), ParseTime(message.Time), zone).UtcDateTime,
                });

            db.Events.Add(ev);
            added++;
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        Console.WriteLine($"Demo data ready: {added} events added, {existingEvents.Count} already present, {contacts.Length} community contacts.");
        if (password is not null)
            Console.WriteLine($"Demo sign-in: {ViewerEmail} / {password}");
        else
            Console.WriteLine($"Demo sign-in: {ViewerEmail} (password unchanged).");

        async Task<string> PersonAsync(string name)
        {
            if (people.TryGetValue(name, out var personId))
                return personId;

            personId = $"rodda-demo-person-{StableId("person", name.ToUpperInvariant())}";
            await CreateUserAsync(identities, personId, name);
            people.Add(name, personId);
            return personId;
        }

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

    private static async Task CreateUserAsync(
        UserManager<UserEntity> identities, string id, string name, string? email = null, string? password = null)
    {
        if (await identities.FindByIdAsync(id) is not null)
            return;

        email ??= $"{id}@rodda.example";
        var user = new UserEntity { Id = id, DisplayName = name, UserName = email, Email = email, EmailConfirmed = true };
        var result = password is null ? await identities.CreateAsync(user) : await identities.CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException($"Could not create demo user {name}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
    }

    private static async Task<T> ReadAsync<T>(string directory, string file)
    {
        await using var input = File.OpenRead(Path.Combine(directory, file));
        return await JsonSerializer.DeserializeAsync<T>(input, FixtureOptions)
            ?? throw new InvalidDataException($"Missing demo records in {file}.");
    }

    private static string StableId(string kind, string key) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"rodda-demo/{kind}/{key}")).AsSpan(0, 16)).ToString();

    private static DateOnly EventDate(DemoEvent fixture) =>
        fixture.EventDateIso is { } iso
            ? DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateOnly.ParseExact(fixture.DateLine.Split(' ', 2)[1], "d MMMM yyyy", CultureInfo.InvariantCulture);

    private static TimeOnly ParseTime(string value) =>
        TimeOnly.ParseExact(value.Replace('.', ':'), "H:mm", CultureInfo.InvariantCulture);

    private static DateTimeOffset AtLocalTime(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static SignupMode ParseSignupMode(string? mode) =>
        Enum.TryParse<SignupMode>(mode, ignoreCase: true, out var parsed) ? parsed : SignupMode.Available;

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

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
