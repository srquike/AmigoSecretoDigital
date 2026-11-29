using System.Security.Cryptography;
using AmigoSecretoDigital.Application;
using AmigoSecretoDigital.Application.Abstractions;
using AmigoSecretoDigital.Domain;

namespace AmigoSecretoDigital.Web.Services;

/// <summary>Clickable prototype data only. Tokens, phrases, and assignments are not production security.</summary>
public sealed class DemoFamilyService
{
    private readonly Dictionary<string, DemoExchangeState> _exchanges = new(StringComparer.Ordinal);

    public DemoFamilyService()
    {
        var christmas = CreateState("navidad-familia", "Navidad en familia", new(2026, 12, 24), 25, 8,
            "Un regalo bonito, hecho o comprado con cariño. Tope de $25.", "demo-navidad-familia-2026");
        AddSeedParticipant(christmas, "María", 32, Sex.Female, "MR");
        AddSeedParticipant(christmas, "Carlos", 36, Sex.Male, "CM");
        AddSeedParticipant(christmas, "Abuela Rosa", 68, Sex.Female, "AR");
        AddSeedParticipant(christmas, "Claudia", 41, Sex.Female, "CL");
        AddSeedParticipant(christmas, "Diego", 17, Sex.Male, "DG");
        AddSeedParticipant(christmas, "Sofía", 25, Sex.Female, "SF");
        _exchanges.Add(christmas.Id, christmas);

        var newYear = CreateState("nochevieja", "Amigo Secreto de Año Nuevo", new(2026, 12, 31), 20, 6,
            "Un detalle hecho con cariño. Presupuesto máximo de $20.", "demo-intercambio-ano-nuevo-2026");
        AddSeedParticipant(newYear, "Roberto", 44, Sex.Male, "RB");
        AddSeedParticipant(newYear, "Elena", 39, Sex.Female, "EL");
        AddSeedParticipant(newYear, "Mateo", 21, Sex.Male, "MT");
        AddSeedParticipant(newYear, "Lucía", 19, Sex.Female, "LU");
        _exchanges.Add(newYear.Id, newYear);

        var lastYear = CreateState("navidad-2025", "Navidad en familia 2025", new(2025, 12, 24), 15, 6,
            "Intercambio familiar de diciembre.", "demo-navidad-familia-2025");
        AddSeedParticipant(lastYear, "María", 32, Sex.Female, "MR");
        AddSeedParticipant(lastYear, "Carlos", 36, Sex.Male, "CM");
        AddSeedParticipant(lastYear, "Rosa", 68, Sex.Female, "RO");
        AddSeedParticipant(lastYear, "Claudia", 41, Sex.Female, "CL");
        AddSeedParticipant(lastYear, "Diego", 17, Sex.Male, "DG");
        AddSeedParticipant(lastYear, "Sofía", 25, Sex.Female, "SF");
        lastYear.RegistrationClosed = true;
        for (var index = 0; index < lastYear.Participants.Count; index++)
            lastYear.Assignments[lastYear.Participants[index].Id] = lastYear.Participants[(index + 1) % lastYear.Participants.Count].Id;
        _exchanges.Add(lastYear.Id, lastYear);

        ActiveExchangeId = christmas.Id;
    }

    private DemoExchangeState Active => _exchanges[ActiveExchangeId];

    public string ActiveExchangeId { get; private set; } = string.Empty;
    public string ExchangeName => Active.Name;
    public string OrganizerName => "María";
    public string ExchangeInviteCode => Active.InviteCode;
    public string ExchangeInvitePath => $"/join/{Active.InviteCode}";
    public DateOnly EventDate => Active.EventDate;
    public decimal Budget => Active.Budget;
    public string Conditions => Active.Conditions;
    public bool RegistrationClosed => Active.RegistrationClosed;
    public bool IsDrawn => Active.Assignments.Count == RegisteredCount && RegisteredCount > 0;
    public int ExpectedParticipants => Active.ExpectedParticipants;
    public IReadOnlyList<DemoParticipant> Participants => Active.Participants;
    public bool IsParticipantAssigned(Guid participantId) => Active.Assignments.ContainsKey(participantId);
    public bool HasActiveAssignmentLink(Guid participantId) => Active.Participants
        .Any(person => person.Id == participantId && !string.IsNullOrWhiteSpace(person.AssignmentCode) && !person.AssignmentLinkUsed);
    public int RegisteredCount => Active.Participants.Count(person => person.IsRegistered);
    public int DaysUntilEvent => Math.Max(0, (EventDate.DayNumber - DateOnly.FromDateTime(DateTime.Today).DayNumber));
    public int ProgressPercent => ExpectedParticipants == 0
        ? 0
        : Math.Min(100, (int)Math.Round(RegisteredCount * 100d / ExpectedParticipants));

    public IReadOnlyList<DemoExchangeCard> GetExchangeCards() => _exchanges.Values
        .Select(state => new DemoExchangeCard(
            state.Id,
            state.Name,
            state.EventDate,
            state.Budget,
            state.Participants.Count(person => person.IsRegistered),
            state.ExpectedParticipants,
            GetStatusLabel(state),
            GetStatusClass(state),
            state.Id == ActiveExchangeId))
        .OrderBy(card => card.EventDate < DateOnly.FromDateTime(DateTime.Today) ? 1 : 0)
        .ThenBy(card => card.EventDate)
        .ToList();

    public bool SelectExchange(string? exchangeId)
    {
        if (exchangeId is null || !_exchanges.ContainsKey(exchangeId))
            return false;

        ActiveExchangeId = exchangeId;
        return true;
    }

    public bool SelectExchangeByInviteCode(string? inviteCode)
    {
        var state = _exchanges.Values.FirstOrDefault(exchange => exchange.InviteCode == inviteCode);
        if (state is null)
            return false;

        ActiveExchangeId = state.Id;
        return true;
    }

    public string AvatarTone(Guid participantId)
    {
        var palette = new[] { "avatar-green", "avatar-sand", "avatar-rose", "avatar-blue" };
        var index = Active.Participants.FindIndex(person => person.Id == participantId);
        return palette[Math.Max(0, index) % palette.Length];
    }

    public IReadOnlyList<string> Join(
        string? exchangeInviteCode,
        string displayName,
        int age,
        Sex sex)
    {
        if (!SelectExchangeByInviteCode(exchangeInviteCode))
            return ["Este enlace de intercambio no es válido."];

        var errors = ExchangeRules.ValidateParticipant(displayName, age, sex).ToList();
        if (RegistrationClosed)
            errors.Add("Las inscripciones de este intercambio ya están cerradas.");
        if (RegisteredCount >= ExchangeRules.MaximumParticipants)
            errors.Add($"El intercambio alcanzó el máximo de {ExchangeRules.MaximumParticipants} participantes.");
        if (Active.Participants.Any(person => person.IsRegistered && string.Equals(person.DisplayName, displayName.Trim(), StringComparison.OrdinalIgnoreCase)))
            errors.Add("Ya hay una persona registrada con ese nombre o apodo.");
        if (errors.Count != 0)
            return errors;

        var participant = new DemoParticipant(
            Guid.NewGuid(), displayName.Trim(), age, sex, true,
            string.Concat(displayName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(part => char.ToUpperInvariant(part[0]))));
        Active.Participants.Add(participant);
        return [];
    }

    public bool CloseRegistration()
    {
        if (RegistrationClosed || RegisteredCount < ExchangeRules.MinimumParticipants)
            return false;

        Active.RegistrationClosed = true;
        return true;
    }

    public string? CreateAssignmentLink(Guid participantId)
    {
        lock (Active.SyncRoot)
        {
            if (!RegistrationClosed || !Active.Participants.Any(person => person.IsRegistered && person.Id == participantId))
                return null;

            var participant = Active.Participants.First(person => person.Id == participantId);
            participant.AssignmentCode = CreateToken();
            participant.AssignmentLinkUsed = false;
            return $"/reveal/{participant.AssignmentCode}";
        }
    }

    public PrivateAssignment? AssignAndReveal(string? assignmentCode)
    {
        foreach (var exchange in _exchanges.Values)
        {
            var participant = exchange.Participants.FirstOrDefault(person => person.IsRegistered && person.AssignmentCode == assignmentCode);
            if (participant is null) continue;
            lock (exchange.SyncRoot)
            {
                if (participant.AssignmentLinkUsed) return null;

                ActiveExchangeId = exchange.Id;
                if (!exchange.Assignments.TryGetValue(participant.Id, out var recipientId))
                {
                    var givers = exchange.Participants.Where(person => person.IsRegistered && !exchange.Assignments.ContainsKey(person.Id)).ToList();
                    var assignedRecipients = exchange.Assignments.Values.ToHashSet();
                    var recipients = exchange.Participants.Where(person => person.IsRegistered && !assignedRecipients.Contains(person.Id)).ToList();
                    var eligible = recipients.Where(candidate => candidate.Id != participant.Id &&
                        (givers.Count > 2 || givers.Count == 1 || givers.Single(other => other.Id != participant.Id).Id !=
                            recipients.Single(other => other.Id != candidate.Id).Id)).ToList();
                    if (eligible.Count == 0) return null;

                    recipientId = eligible[Random.Shared.Next(eligible.Count)].Id;
                    exchange.Assignments[participant.Id] = recipientId;
                }

                participant.AssignmentLinkUsed = true;
                var recipientName = exchange.Participants.FirstOrDefault(person => person.Id == recipientId)?.DisplayName;
                return recipientName is null ? null : new PrivateAssignment(recipientName, GiftPhraseCatalog.Pick());
            }
        }

        return null;
    }

    public string? GetRecipientName(Guid participantId)
    {
        if (!Active.Assignments.TryGetValue(participantId, out var recipientId))
            return null;

        return Active.Participants.FirstOrDefault(person => person.Id == recipientId)?.DisplayName;
    }

    public string CreateDemoExchange(string name, DateOnly eventDate, string conditions, decimal? budget, int expectedParticipants)
    {
        var id = Guid.NewGuid().ToString("N");
        var state = CreateState(id, name.Trim(), eventDate, budget ?? 0, expectedParticipants, conditions.Trim(), CreateToken());
        AddSeedParticipant(state, "María", 32, Sex.Female, "MR");
        _exchanges.Add(id, state);
        ActiveExchangeId = id;
        return id;
    }

    public bool DeleteActiveExchange()
    {
        if (!_exchanges.Remove(ActiveExchangeId))
            return false;

        ActiveExchangeId = _exchanges.Values.FirstOrDefault()?.Id ?? string.Empty;
        return true;
    }

    private static DemoExchangeState CreateState(string id, string name, DateOnly eventDate, decimal budget, int expectedParticipants, string conditions, string inviteCode) =>
        new(id, name, eventDate, budget, expectedParticipants, conditions, inviteCode);

    private static void AddSeedParticipant(DemoExchangeState state, string displayName, int age, Sex sex, string initials) =>
        state.Participants.Add(new DemoParticipant(Guid.NewGuid(), displayName, age, sex, true, initials));

    private static string GetStatusLabel(DemoExchangeState state)
    {
        if (state.EventDate < DateOnly.FromDateTime(DateTime.Today)) return "Finalizado";
        if (state.Assignments.Count == state.Participants.Count && state.Assignments.Count > 0) return "Sorteo realizado";
        if (state.RegistrationClosed) return "Inscripción cerrada";
        return "Inscripciones abiertas";
    }

    private static string GetStatusClass(DemoExchangeState state)
    {
        if (state.EventDate < DateOnly.FromDateTime(DateTime.Today)) return "status-complete";
        if (state.Assignments.Count == state.Participants.Count && state.Assignments.Count > 0) return "status-drawn";
        if (state.RegistrationClosed) return "status-ready";
        return "status-open";
    }

    private static string CreateToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    private sealed class DemoExchangeState(
        string id,
        string name,
        DateOnly eventDate,
        decimal budget,
        int expectedParticipants,
        string conditions,
        string inviteCode)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public DateOnly EventDate { get; } = eventDate;
        public decimal Budget { get; } = budget;
        public int ExpectedParticipants { get; } = expectedParticipants;
        public string Conditions { get; } = conditions;
        public string InviteCode { get; } = inviteCode;
        public object SyncRoot { get; } = new();
        public bool RegistrationClosed { get; set; }
        public List<DemoParticipant> Participants { get; } = [];
        public Dictionary<Guid, Guid> Assignments { get; } = [];
    }
}

public sealed class DemoParticipant(
    Guid id,
    string displayName,
    int age,
    Sex sex,
    bool isRegistered,
    string initials)
{
    public Guid Id { get; } = id;
    public string DisplayName { get; set; } = displayName;
    public int Age { get; set; } = age;
    public Sex Sex { get; set; } = sex;
    public bool IsRegistered { get; set; } = isRegistered;
    public string Initials { get; } = initials;
    public string? AssignmentCode { get; set; }
    public bool AssignmentLinkUsed { get; set; }
}

public sealed record DemoExchangeCard(
    string Id,
    string Name,
    DateOnly EventDate,
    decimal Budget,
    int RegisteredCount,
    int ExpectedParticipants,
    string StatusLabel,
    string StatusClass,
    bool IsActive);
