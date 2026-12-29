// ATM customer mode demo — the card session of a cash machine, as an API.
// Original demo code with fictional data, modelled on the WPF ATM customer-mode flow:
// insert card -> PIN (3 attempts, then the card is retained) -> menu (balance, withdrawal,
// deposit) -> amount (fast amounts or a multiple of the smallest note) -> denomination mix
// from the cassettes -> dispense -> receipt. Every rule is enforced server-side.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

var machine = new Machine();
machine.SeedCard("4000 1234 5678 9010", "1234", 5_000.00m);
machine.SeedCard("4000 9876 5432 1098", "9999", 120.00m);

app.MapPost("/api/session/start", (StartRequest body) =>
{
    if (string.IsNullOrWhiteSpace(body.CardNumber))
        return Results.BadRequest(new { errors = new[] { "Card number is required" } });
    var (ok, sessionOrError) = machine.StartSession(body.CardNumber.Replace(" ", "").Trim());
    return ok ? Results.Ok(sessionOrError) : Results.BadRequest(new { errors = new[] { sessionOrError } });
});

app.MapPost("/api/session/{id}/pin", (string id, PinRequest body) =>
{
    var (ok, message, state) = machine.SubmitPin(id, body.Pin);
    return ok ? Results.Ok(new { message, state }) : Results.BadRequest(new { errors = new[] { message }, state });
});

app.MapGet("/api/session/{id}/balance", (string id) =>
{
    var (ok, message, balance) = machine.GetBalance(id);
    return ok ? Results.Ok(new { balance, message }) : Results.BadRequest(new { errors = new[] { message } });
});

app.MapPost("/api/session/{id}/withdraw", (string id, WithdrawRequest body) =>
{
    var errors = new List<string>();
    if (body.Amount <= 0) errors.Add("Amount must be greater than zero");
    if (errors.Count > 0) return Results.BadRequest(new { errors });

    var (ok, message, receipt) = machine.Withdraw(id, body.Amount);
    return ok
        ? Results.Ok(new { message, receipt })
        : Results.BadRequest(new { errors = new[] { message } });
});

app.MapPost("/api/session/{id}/deposit", (string id, DepositRequest body) =>
{
    var (ok, message, receipt) = machine.Deposit(id, body.Amount);
    return ok ? Results.Ok(new { message, receipt }) : Results.BadRequest(new { errors = new[] { message } });
});

app.MapGet("/api/session/{id}", (string id) =>
{
    var state = machine.GetState(id);
    return state == null ? Results.NotFound(new { message = "Session not found - insert the card again" }) : Results.Ok(state);
});

app.Run();

// ---------- in-memory model (demo only - no hardware, no database) ----------

record StartRequest(string CardNumber);
record PinRequest(string Pin);
record WithdrawRequest(decimal Amount);
record DepositRequest(decimal Amount);

record SessionState(string SessionId, string CardNumber, string Stage, int PinAttemptsLeft);

record ReceiptRow(string Description, string Value);

record Receipt(string Reference, IReadOnlyList<ReceiptRow> Rows);

class Card
{
    public required string CardNumber { get; set; }
    public required string Pin { get; set; }
    public decimal Balance { get; set; }
    public bool Retained { get; set; }
}

class Session
{
    public required string Id { get; set; }
    public required Card Card { get; set; }
    public string Stage { get; set; } = "pin"; // pin -> menu -> done
    public int PinAttempts { get; set; }
    public decimal WithdrawnToday { get; set; }
    public int Receipts { get; set; }
}

class Machine
{
    private const int MaxPinAttempts = 3;
    private const decimal DailyWithdrawLimit = 2_000.00m;
    private const int SmallestNote = 100;
    private static readonly int[] NoteValues = [500, 200, 100];
    // the demo cassette: what the machine physically holds
    private readonly Dictionary<int, int> _cassette = new() { [500] = 20, [200] = 50, [100] = 100 };

    private readonly object _gate = new();
    private readonly List<Card> _cards = [];
    private readonly List<Session> _sessions = [];
    private int _sessionId;
    private int _receiptId;

    public void SeedCard(string cardNumber, string pin, decimal balance) =>
        _cards.Add(new Card { CardNumber = cardNumber.Replace(" ", ""), Pin = pin, Balance = balance });

    public (bool, object) StartSession(string cardNumber)
    {
        lock (_gate)
        {
            var card = _cards.FirstOrDefault(c => c.CardNumber == cardNumber);
            if (card == null) return (false, "Card not recognised by this machine");
            if (card.Retained) return (false, "This card was retained after too many PIN attempts");
            var session = new Session { Id = $"S{++_sessionId:0000}", Card = card };
            _sessions.Add(session);
            return (true, new SessionState(session.Id, card.CardNumber, session.Stage, MaxPinAttempts));
        }
    }

    public (bool, string, SessionState?) SubmitPin(string id, string pin)
    {
        lock (_gate)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == id);
            if (session == null) return (false, "Session not found - insert the card again", null);
            if (session.Stage != "pin") return (false, "PIN already accepted", State(session));

            session.PinAttempts++;
            if (pin == session.Card.Pin)
            {
                session.Stage = "menu";
                return (true, "PIN accepted", State(session));
            }
            if (session.PinAttempts >= MaxPinAttempts)
            {
                session.Card.Retained = true;
                session.Stage = "done";
                _sessions.Remove(session);
                return (false, "Too many incorrect attempts - card retained. Contact your bank.", null);
            }
            return (false, $"Incorrect PIN - {MaxPinAttempts - session.PinAttempts} attempt(s) left", State(session));
        }
    }

    public (bool, string, decimal) GetBalance(string id)
    {
        lock (_gate)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == id);
            if (session == null || session.Stage != "menu") return (false, "No active menu session - insert the card and enter the PIN", 0);
            return (true, "Balance inquiry", session.Card.Balance);
        }
    }

    public (bool, string, Receipt?) Withdraw(string id, decimal amount)
    {
        lock (_gate)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == id);
            if (session == null || session.Stage != "menu") return (false, "No active menu session - insert the card and enter the PIN", null);
            if (amount % SmallestNote != 0)
                return (false, $"Amount must be a multiple of AED {SmallestNote} (the smallest note this machine dispenses)", null);
            if (amount > session.Card.Balance)
                return (false, "Insufficient balance on the card", null);
            if (session.WithdrawnToday + amount > DailyWithdrawLimit)
                return (false, $"Daily withdrawal limit exceeded: AED {DailyWithdrawLimit:0.00} per day, AED {session.WithdrawnToday:0.00} already withdrawn", null);
            if (amount > CassetteTotal())
                return (false, "Amount exceeds the cash available in this machine", null);

            var mix = DispenseMix(amount);
            if (mix == null) return (false, "The cassettes cannot compose this amount with the available notes", null);
            foreach (var (note, count) in mix) _cassette[note] -= count;

            session.Card.Balance -= amount;
            session.WithdrawnToday += amount;
            return (true, "Cash dispensed", ReceiptFor(session, "Cash withdrawal", amount, mix));
        }
    }

    public (bool, string, Receipt?) Deposit(string id, decimal amount)
    {
        lock (_gate)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == id);
            if (session == null || session.Stage != "menu") return (false, "No active menu session - insert the card and enter the PIN", null);
            if (amount <= 0 || amount % SmallestNote != 0)
                return (false, $"Deposit must be a positive multiple of AED {SmallestNote}", null);

            session.Card.Balance += amount;
            var mix = DispenseMix(amount);
            if (mix != null) foreach (var (note, count) in mix) _cassette[note] += count; // acceptor adds to the cassettes
            return (true, "Cash accepted", ReceiptFor(session, "Cash deposit", amount, mix));
        }
    }

    public SessionState? GetState(string id)
    {
        lock (_gate)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == id);
            return session == null ? null : State(session);
        }
    }

    private SessionState State(Session s) => new(s.Id, s.Card.CardNumber, s.Stage, MaxPinAttempts - s.PinAttempts);

    private Receipt ReceiptFor(Session session, string title, decimal amount, IReadOnlyDictionary<int, int>? mix)
    {
        var rows = new List<ReceiptRow>
        {
            new("CARD", "**** **** **** " + session.Card.CardNumber[^4..]),
            new("TYPE", title),
            new("AMOUNT", $"AED {amount:0.00}"),
        };
        if (mix != null)
            rows.Add(new("NOTES", string.Join(" + ", mix.Select(k => $"{k.Value} x AED {k.Key}"))));
        rows.Add(new("BALANCE", $"AED {session.Card.Balance:0.00}"));
        return new Receipt($"ATM-{DateTime.Now:yyyyMMdd}-{++_receiptId:000}", rows);
    }

    private decimal CassetteTotal()
    {
        lock (_gate) return _cassette.Sum(k => (decimal)k.Key * k.Value);
    }

    private Dictionary<int, int>? DispenseMix(decimal amount)
    {
        // greedy from the largest note, exactly like a dispenser composes from its cassettes
        lock (_gate)
        {
            var remaining = amount;
            var mix = new Dictionary<int, int>();
            foreach (var note in NoteValues)
            {
                var want = (int)(remaining / note);
                var take = Math.Min(want, _cassette.TryGetValue(note, out var have) ? have : 0);
                if (take > 0) { mix[note] = take; remaining -= (decimal)note * take; }
            }
            return remaining == 0 ? mix : null;
        }
    }
}
