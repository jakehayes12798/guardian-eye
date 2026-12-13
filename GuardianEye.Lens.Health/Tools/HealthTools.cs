using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Health.Tools;

/// <summary>
/// Health tools. Every call resolves the caller to a person and applies the ADR-0017 rules in <see cref="AccessService"/>:
/// own records, a child's records (active guardian), or records another person has shared. Tool descriptions are
/// guidance for the assistant, not a security boundary.
/// </summary>
[McpServerToolType]
public partial class HealthTools(
    IDbContextFactory<HealthDbContext> dbFactory,
    IDbContextFactory<CoreDbContext> coreFactory,
    AccessService access,
    HealthImporter importer,
    ProviderDirectory directory,
    EpicWebSignIn? epicSignIn = null,
    CareReminderService? reminders = null
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static string Ser(object o) => JsonSerializer.Serialize(o, Json);

    private static bool Allowed(Reach reach, string sensitivity) =>
        reach == Reach.All || (reach == Reach.Standard && sensitivity == Sensitivity.Standard);

    private static DateTimeOffset? ParseDate(string? s) =>
        string.IsNullOrWhiteSpace(s)
            ? null
            : FhirFields.ParseFhirDate(s)
                ?? throw new ArgumentException($"'{s}' is not a date. Use yyyy-MM-dd.");

    [
        McpServerTool(Name = "list_health_people", ReadOnly = true),
        Description(
            "Use this to find out whose health records the signed-in person may see: themself, their children, and anyone who has shared with them. Say 'me' in other health tools for the signed-in person."
        )
    ]
    public async Task<string> ListHealthPeople()
    {
        var caller = await access.GetCallerAsync();
        var people = await access.SubjectsAsync(caller);
        return Ser(
            new
            {
                signedInAs = caller.Name,
                linkedToPerson = caller.PersonId is not null,
                people = people.Select(p => new
                {
                    name = p.Name,
                    relationship = p.Relationship,
                    includesSensitive = p.Reach == Reach.All,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "list_health_providers", ReadOnly = true),
        Description(
            "Use this to find out which health systems the household has records from (for example 'which health systems do I have?') and which records refresh on their own: for each connected person and system it gives the status, when it last synced, whether it needs a new sign-in, and any last error with a next step. Report errors and next steps in plain words. When a system needs a new sign-in, or a person has none yet, offer start_epic_connection: it returns a link the person opens on any device to sign in to their own patient portal. Only people and systems the signed-in person may see are listed. Never guess; say when nothing is connected."
        )
    ]
    public async Task<string> ListHealthProviders() => Ser(await directory.ListAsync());

    [
        McpServerTool(Name = "search_health_records", ReadOnly = true),
        Description(
            "Use this for any question about a person's health: conditions, medications, allergies, immunizations, lab results and vitals, visits, procedures. person is a name or 'me' (default). Filters: resourceType (Observation, Condition, MedicationRequest, MedicationStatement, Immunization, AllergyIntolerance, Encounter, Procedure, DiagnosticReport, DocumentReference), text matches the name or code, from and to are yyyy-MM-dd. This returns everything ever recorded, including stopped medications and resolved conditions: for what a person has now, use get_current_health_list instead. Returns compact rows; call get_health_record for full detail. Only records the signed-in person is allowed to see are returned. Never guess values that are not in the results, and never read someone's records unless they asked about that person."
        )
    ]
    public async Task<string> SearchHealthRecords(
        string? person = null,
        string? resourceType = null,
        string? text = null,
        [Description("yyyy-MM-dd")] string? from = null,
        [Description("yyyy-MM-dd")] string? to = null,
        int limit = 30
    )
    {
        var (subject, caller) = await access.ResolveAsync(person, "search_health_records");
        var f = ParseDate(from);
        var t = ParseDate(to);
        await using var db = await dbFactory.CreateDbContextAsync();
        var q = db
            .Resources.AsNoTracking()
            .Where(r => r.SubjectId == subject.Id && r.IsCurrent && r.ResourceType != "List");
        if (subject.Reach == Reach.Standard)
            q = q.Where(r => r.Sensitivity == Sensitivity.Standard);
        if (!string.IsNullOrWhiteSpace(resourceType))
            q = q.Where(r => r.ResourceType == resourceType.Trim());
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pattern =
                "%"
                + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")
                + "%";
            q = q.Where(r => EF.Functions.ILike(r.Display ?? "", pattern) || r.Code == text.Trim());
        }
        if (f is not null)
            q = q.Where(r => r.EffectiveAt >= f);
        if (t is not null)
            q = q.Where(r => r.EffectiveAt <= t);
        var rows = await q.OrderByDescending(r => r.EffectiveAt)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync();
        var providers = await db.Providers.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
        await access.LogReadAsync(caller, subject.Id, "search_health_records", rows.Count);
        return Ser(
            new
            {
                person = subject.Name,
                count = rows.Count,
                records = rows.Select(r => new
                {
                    id = r.Id,
                    type = r.ResourceType,
                    date = r.EffectiveAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    display = r.Display,
                    code = r.Code,
                    codeSystem = r.CodeSystem,
                    sensitivity = r.Sensitivity,
                    provider = r.ProviderId is { } p ? providers.GetValueOrDefault(p) : null,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "get_health_record", ReadOnly = true),
        Description(
            "Returns one health record in full (the FHIR resource as the source sent it, plus where it came from) by id from search_health_records."
        )
    ]
    public async Task<string> GetHealthRecord(string id)
    {
        if (!Guid.TryParse(id, out var rid))
            throw new ArgumentException("id must be a record id from search_health_records.");
        var caller = await access.GetCallerAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var r = await db.Resources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == rid);
        Reach reach = Reach.None;
        if (r is not null && caller.PersonId is { } me)
        {
            await using var core = await coreFactory.CreateDbContextAsync();
            reach = await AccessService.ReachAsync(core, me, r.SubjectId);
        }
        if (r is null || !Allowed(reach, r.Sensitivity))
        {
            await access.LogAsync(caller, r?.SubjectId, "get_health_record", "denied", 0);
            throw new InvalidOperationException("No such record that you may see.");
        }
        await access.LogReadAsync(caller, r.SubjectId, "get_health_record", 1);
        var provider = r.ProviderId is { } p
            ? await db
                .Providers.AsNoTracking()
                .Where(x => x.Id == p)
                .Select(x => x.Name)
                .FirstOrDefaultAsync()
            : null;
        using var doc = JsonDocument.Parse(r.Resource);
        return Ser(
            new
            {
                id = r.Id,
                type = r.ResourceType,
                version = r.Version,
                sensitivity = r.Sensitivity,
                provider,
                sourceDocumentId = r.SourceDocumentId,
                importedAt = r.IngestedAt,
                mapping = r.MappingVersion,
                resource = doc.RootElement,
            }
        );
    }

    [
        McpServerTool(Name = "list_health_documents", ReadOnly = true),
        Description(
            "Lists imported health document records (FHIR DocumentReference entries, such as clinical PDFs and health-system exports) for a person the signed-in person may see. This is the Health Lens view of person-linked clinical documents; use list_documents for source documents attached to pet records. person is the person's name or 'me'. The caller must have access to that person's health records, and ordinary sharing hides sensitive entries."
        )
    ]
    public async Task<string> ListHealthDocuments(string? person = null)
    {
        var (subject, caller) = await access.ResolveAsync(person, "list_health_documents");
        await using var db = await dbFactory.CreateDbContextAsync();
        var q = db
            .Resources.AsNoTracking()
            .Where(r =>
                r.SubjectId == subject.Id && r.IsCurrent && r.ResourceType == "DocumentReference"
            );
        if (subject.Reach == Reach.Standard)
            q = q.Where(r => r.Sensitivity == Sensitivity.Standard);
        var rows = await q.OrderByDescending(r => r.IngestedAt).Take(100).ToListAsync();
        var providers = await db.Providers.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
        await access.LogReadAsync(caller, subject.Id, "list_health_documents", rows.Count);
        return Ser(
            new
            {
                person = subject.Name,
                documents = rows.Select(r => new
                {
                    id = r.Id,
                    name = r.Display,
                    importedAt = r.IngestedAt,
                    provider = r.ProviderId is { } p ? providers.GetValueOrDefault(p) : null,
                    sensitivity = r.Sensitivity,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "get_current_health_list", ReadOnly = true),
        Description(
            "Use this for what a person has NOW, as opposed to ever: kind is 'medications', 'problems' (conditions) or 'allergies'. It returns the list from each provider's most recent document, with the date that list was current. search_health_records returns everything ever recorded, including stopped medications and resolved conditions, so use this tool, not search, to answer 'what am I on?' or 'what are my current conditions?'. Report the as-of date, because a list is only as current as the last import. Only records the signed-in person may see are returned."
        )
    ]
    public async Task<string> GetCurrentHealthList(string kind, string? person = null)
    {
        // Medication lists from documents point at MedicationStatement records; lists built from a live feed point at MedicationRequest.
        var (types, loinc) = kind.Trim().ToLowerInvariant() switch
        {
            "medications" or "medication" => (
                new[] { "MedicationStatement", "MedicationRequest" },
                "10160-0"
            ),
            "problems" or "conditions" => (new[] { "Condition" }, "11450-4"),
            "allergies" => (new[] { "AllergyIntolerance" }, "48765-2"),
            _ => throw new ArgumentException("kind must be medications, problems or allergies."),
        };
        var (subject, caller) = await access.ResolveAsync(person, "get_current_health_list");
        await using var db = await dbFactory.CreateDbContextAsync();
        var lists = await db
            .Resources.AsNoTracking()
            .Where(r =>
                r.SubjectId == subject.Id
                && r.IsCurrent
                && r.ResourceType == "List"
                && r.Code == loinc
                && r.EffectiveAt != null
            )
            .ToListAsync();
        var providers = await db.Providers.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
        var results = new List<object>();
        foreach (var byProvider in lists.GroupBy(l => l.ProviderId))
        {
            var asOf = byProvider.Max(l => l.EffectiveAt);
            var ids = new HashSet<string>();
            foreach (var l in byProvider.Where(l => l.EffectiveAt == asOf))
            {
                using var doc = JsonDocument.Parse(l.Resource);
                if (!doc.RootElement.TryGetProperty("entry", out var entries))
                    continue;
                foreach (var e in entries.EnumerateArray())
                    if (
                        e.TryGetProperty("item", out var item)
                        && item.TryGetProperty("reference", out var rf)
                        && rf.GetString() is { } s
                        && types.FirstOrDefault(t => s.StartsWith(t + "/")) is { } t
                    )
                        ids.Add(s[(t.Length + 1)..]);
            }
            var rows = await db
                .Resources.AsNoTracking()
                .Where(r =>
                    r.SubjectId == subject.Id
                    && r.ProviderId == byProvider.Key
                    && r.IsCurrent
                    && types.Contains(r.ResourceType)
                    && ids.Contains(r.FhirId)
                )
                .ToListAsync();
            var visible = rows.Where(r => Allowed(subject.Reach, r.Sensitivity))
                .OrderBy(r => r.Display)
                .ToList();
            results.Add(
                new
                {
                    provider = byProvider.Key is { } p ? providers.GetValueOrDefault(p) : null,
                    asOf = asOf?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    count = visible.Count,
                    withheldAsSensitive = rows.Count - visible.Count,
                    items = visible.Select(r => new
                    {
                        id = r.Id,
                        display = r.Display,
                        code = r.Code,
                        since = r.EffectiveAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        sensitivity = r.Sensitivity,
                    }),
                }
            );
        }
        await access.LogReadAsync(caller, subject.Id, "get_current_health_list", results.Count);
        return Ser(
            new
            {
                person = subject.Name,
                kind = types[0],
                note = results.Count == 0
                    ? "No current list has been imported for this person."
                    : "Each provider's list is from its most recent imported document; items not on it were stopped, resolved or never listed.",
                sources = results,
            }
        );
    }

    [
        McpServerTool(Name = "list_health_shares", ReadOnly = true),
        Description(
            "Shows who the signed-in person shares their health records with, who shares with them, and any guardian relationships, with each share's id so it can be revoked."
        )
    ]
    public async Task<string> ListHealthShares()
    {
        var caller = await access.GetCallerAsync();
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException("This login is not linked to a person.");
        await using var core = await coreFactory.CreateDbContextAsync();
        var now = DateTimeOffset.UtcNow;
        var names = await core
            .DataSubjects.AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.DisplayName);
        var children = await core
            .Guardianships.AsNoTracking()
            .Where(g => g.GuardianId == me)
            .Select(g => g.ChildId)
            .ToListAsync();
        var mine = children.Append(me).ToList();
        var grants = (
            await core
                .AccessGrants.AsNoTracking()
                .Where(g =>
                    g.Domain == AccessService.Domain
                    && g.RevokedAt == null
                    && (mine.Contains(g.SubjectId) || g.GranteeId == me)
                )
                .ToListAsync()
        )
            .Where(g => g.IsActive(now))
            .ToList();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var guardianships = await core
            .Guardianships.AsNoTracking()
            .Where(g => g.GuardianId == me || g.ChildId == me)
            .ToListAsync();
        return Ser(
            new
            {
                sharedByYouOrYourChildren = grants
                    .Where(g => g.SubjectId != me || true)
                    .Where(g => mine.Contains(g.SubjectId))
                    .Select(g => new
                    {
                        shareId = g.Id,
                        records = names[g.SubjectId],
                        with = names[g.GranteeId],
                        includesSensitive = g.IncludesSensitive,
                        expires = g.ExpiresAt,
                        since = g.CreatedAt,
                    }),
                sharedWithYou = grants
                    .Where(g => g.GranteeId == me)
                    .Select(g => new
                    {
                        shareId = g.Id,
                        records = names[g.SubjectId],
                        includesSensitive = g.IncludesSensitive,
                        expires = g.ExpiresAt,
                    }),
                guardianships = guardianships.Select(g => new
                {
                    guardian = names[g.GuardianId],
                    child = names[g.ChildId],
                    active = g.StartsOn <= today && (g.EndsOn == null || g.EndsOn >= today),
                }),
            }
        );
    }

    [
        McpServerTool(Name = "revoke_health_share", Destructive = true),
        Description(
            "Withdraws a share by id (from list_health_shares). The person whose records they are, their guardian, or the person receiving the share can do this. It takes effect immediately and is logged. Confirm with the user first."
        )
    ]
    public async Task<string> RevokeHealthShare(string shareId)
    {
        if (!Guid.TryParse(shareId, out var gid))
            throw new ArgumentException("shareId must be an id from list_health_shares.");
        var caller = await access.GetCallerAsync();
        var g = await access.RevokeGrantAsync(caller, gid);
        return Ser(new { revoked = g.Id, at = g.RevokedAt });
    }

    [
        McpServerTool(Name = "get_health_access_log", ReadOnly = true),
        Description(
            "Shows who has looked at the signed-in person's health records (and their children's), including refused attempts, newest first."
        )
    ]
    public async Task<string> GetHealthAccessLog(int limit = 25)
    {
        var caller = await access.GetCallerAsync();
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException("This login is not linked to a person.");
        await using var core = await coreFactory.CreateDbContextAsync();
        var children = await core
            .Guardianships.AsNoTracking()
            .Where(g => g.GuardianId == me)
            .Select(g => g.ChildId)
            .ToListAsync();
        var mine = children.Append(me).Cast<Guid?>().ToList();
        var names = await core
            .DataSubjects.AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.DisplayName);
        var rows = await core
            .AccessLog.AsNoTracking()
            .Where(l => l.Domain == AccessService.Domain && mine.Contains(l.SubjectId))
            .OrderByDescending(l => l.At)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync();
        return Ser(
            rows.Select(l => new
            {
                at = l.At,
                records = l.SubjectId is { } s ? names.GetValueOrDefault(s) : null,
                viewedBy = l.CallerPersonId is { } c ? names.GetValueOrDefault(c) : l.Actor,
                tool = l.Tool,
                outcome = l.Outcome,
                count = l.Count,
                origin = l.Origin,
            })
        );
    }

    private const string EpicNotSetUp =
        "Connecting a health record from chat is not set up on this server: it needs a default or per-system GuardianEye:Epic:Systems:<n>:ClientId, TokenProjectId, an https RedirectUri and at least one entry under GuardianEye:Epic:Systems (see docs/operations.md, 'Connecting a health record from chat').";

    [
        McpServerTool(Name = "list_connectable_health_systems", ReadOnly = true),
        Description(
            "Use this before start_epic_connection, and to answer 'which health systems can I connect?'. It lists the patient-portal health systems (including Epic and Oracle Health) this server is set up to connect, each with its name and FHIR R4 address (fhirBase) to pass to start_epic_connection. Never guess or look up an address yourself: only a listed system can be connected. If a system the person wants is not listed, say so; the household administrator has to add it."
        )
    ]
    public string ListConnectableHealthSystems()
    {
        var web = epicSignIn is { IsConfigured: true }
            ? epicSignIn
            : throw new InvalidOperationException(EpicNotSetUp);
        return Ser(
            web.ConnectableSystems().Select(s => new { name = s.Name, fhirBase = s.FhirBase })
        );
    }

    [
        McpServerTool(Name = "start_epic_connection"),
        Description(
            "Use this to connect a person's patient-portal health record so it refreshes on its own. person is a name or 'me'; provider is a health system already added with add_health_provider; fhirBase is that system's FHIR R4 address, taken from list_connectable_health_systems (it must be one the server is set up for). Only the person themself, or a guardian of a child, can connect. It returns a sign-in link and nothing secret: give the link to the person, who opens it on any device and signs in to their own portal, then sees a confirmation page. The link works once and expires in about 10 minutes. You never see a password, code or token. Afterwards list_health_providers shows the connection."
        )
    ]
    public async Task<string> StartEpicConnection(
        string provider,
        string fhirBase,
        string? person = null
    )
    {
        var web = epicSignIn is { IsConfigured: true }
            ? epicSignIn
            : throw new InvalidOperationException(EpicNotSetUp);
        var started = await web.StartAsync(person, provider, fhirBase);
        return Ser(
            new
            {
                person = started.Person,
                provider = started.Provider,
                signInLink = started.Url,
                expires = started.ExpiresAt,
                next = "Give the person this link. They open it, sign in with their own MyChart login and approve access; a page then says they can close the tab. The link works once.",
            }
        );
    }

    // --== Local-only tools: not on the gateway allow-list ==-- //

    [
        McpServerTool(Name = "share_health_data"),
        Description(
            "LOCAL ONLY. Lets another person see a person's health records. Only that person or their guardian can share. Standard records only unless includeSensitive is true (mental health and similar). expiresOn is optional (yyyy-MM-dd). Always confirm exactly who, which records, and whether sensitive is included before calling."
        )
    ]
    public async Task<string> ShareHealthData(
        string with,
        string? person = null,
        bool includeSensitive = false,
        [Description("yyyy-MM-dd")] string? expiresOn = null,
        string? note = null
    )
    {
        var caller = await access.GetCallerAsync();
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException("This login is not linked to a person.");
        await using var core = await coreFactory.CreateDbContextAsync();
        var subject = await PersonByName(core, person, me);
        var grantee = await PersonByName(core, with, null);
        var grant = await access.CreateGrantAsync(
            caller,
            subject.Id,
            grantee.Id,
            includeSensitive,
            ParseDate(expiresOn),
            note
        );
        return Ser(
            new
            {
                shareId = grant.Id,
                records = subject.DisplayName,
                with = grantee.DisplayName,
                includesSensitive = grant.IncludesSensitive,
                expires = grant.ExpiresAt,
            }
        );
    }

    [
        McpServerTool(Name = "add_health_provider"),
        Description(
            "LOCAL ONLY. Registers an organization that produces health records. defaultSensitivity is standard or sensitive; everything imported from a 'sensitive' provider is treated as sensitive (for example a psychiatry practice)."
        )
    ]
    public async Task<string> AddHealthProvider(
        string name,
        string? kind = null,
        string defaultSensitivity = "standard",
        string? notes = null
    )
    {
        if (!Sensitivity.IsValid(defaultSensitivity))
            throw new ArgumentException("defaultSensitivity must be standard or sensitive.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A provider needs a name.");
        var hh = await access.HouseholdIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = await db.Providers.FirstOrDefaultAsync(p =>
            p.HouseholdId == hh && p.Name.ToLower() == name.Trim().ToLower()
        );
        if (existing is null)
        {
            existing = new Provider
            {
                HouseholdId = hh,
                Name = name.Trim(),
                Kind = kind,
                DefaultSensitivity = defaultSensitivity,
                Notes = notes,
            };
            db.Providers.Add(existing);
        }
        else
        {
            existing.Kind = kind ?? existing.Kind;
            existing.Notes = notes ?? existing.Notes;
            existing.DefaultSensitivity = Sensitivity.Max(
                existing.DefaultSensitivity,
                defaultSensitivity
            );
        }
        await db.SaveChangesAsync();
        return Ser(
            new
            {
                provider = existing.Name,
                existing.Kind,
                existing.DefaultSensitivity,
            }
        );
    }

    [
        McpServerTool(Name = "import_health_file"),
        Description(
            "LOCAL ONLY. Imports a file from the host PC's health import Pending folder (give the file name only, not a path) for a person: a FHIR R4 Bundle (.json) becomes records; PDFs, XML and other files are kept as documents. Needs the person (yourself or your child) and a provider already added with add_health_provider. sensitivity is standard or sensitive (default standard; a sensitive provider forces sensitive). Does not guess: facts inside a PDF or XML are not extracted automatically."
        )
    ]
    public async Task<string> ImportHealthFile(
        string fileName,
        string provider,
        string? person = null,
        string sensitivity = "standard",
        string? notes = null
    )
    {
        if (!Sensitivity.IsValid(sensitivity))
            throw new ArgumentException("sensitivity must be standard or sensitive.");
        var caller = await access.GetCallerAsync();
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException("This login is not linked to a person.");
        await using var core = await coreFactory.CreateDbContextAsync();
        var subject = await PersonByName(core, person, me);
        var hh = await access.HouseholdIdAsync();
        await using var db = await dbFactory.CreateDbContextAsync();
        var prov =
            await db
                .Providers.AsNoTracking()
                .FirstOrDefaultAsync(p =>
                    p.HouseholdId == hh && p.Name.ToLower() == provider.Trim().ToLower()
                )
            ?? throw new InvalidOperationException(
                $"Unknown provider '{provider}'. Add it first with add_health_provider."
            );
        // Importing is writing: the caller must be the person or their active guardian.
        if (!await AccessService.CanManageAsync(core, me, subject.Id))
            throw new UnauthorizedAccessException(
                "Only a person, or their guardian, can import their records."
            );
        var result = await importer.ImportAsync(hh, subject.Id, prov, sensitivity, fileName, notes);
        return Ser(
            new
            {
                person = subject.DisplayName,
                provider = prov.Name,
                result.DocumentId,
                result.DocumentAlreadyImported,
                result.Added,
                result.Updated,
                result.Skipped,
                result.Unsupported,
                result.Warnings,
            }
        );
    }

    private static async Task<DataSubject> PersonByName(
        CoreDbContext core,
        string? name,
        Guid? defaultTo
    )
    {
        if (
            (
                string.IsNullOrWhiteSpace(name)
                || name.Trim().Equals("me", StringComparison.OrdinalIgnoreCase)
            ) && defaultTo is { } id
        )
            return await core.DataSubjects.AsNoTracking().FirstAsync(s => s.Id == id);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name the person.");
        var people = await core
            .DataSubjects.AsNoTracking()
            .Where(s => s.Kind == DataSubjectKind.Person)
            .ToListAsync();
        return people.FirstOrDefault(s =>
                s.DisplayName.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
            )
            ?? people.SingleOrDefault(s =>
                s.DisplayName.StartsWith(name.Trim(), StringComparison.OrdinalIgnoreCase)
            )
            ?? throw new InvalidOperationException($"No person named '{name}'.");
    }
}
