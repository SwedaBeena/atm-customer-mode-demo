# ATM customer mode — concept demo

A small ASP.NET Core (minimal API) demo of an **ATM customer session**, modelled on the card flow of a WPF ATM application: insert card → PIN (three attempts, then the card is retained) → menu → balance / withdrawal / deposit → receipt.

The interesting parts are the **server-side rules**, exactly where a real ATM enforces them:
- PIN: 3 attempts, wrong card retained
- Withdrawal: multiple of the smallest note (AED 100), card balance, daily limit (AED 2,000), and the cash physically available in the cassettes
- Dispense mix: composed greedily from the cassettes (largest note first), refused when the notes cannot compose the amount
- Receipt with the note mix, card mask and running balance

```bash
dotnet run
# open http://localhost:5xxx (the console prints the URL)
```

Demo cards: `4000 1234 5678 9010` (PIN 1234, AED 5,000) and `4000 9876 5432 1098` (PIN 9999, AED 120).

| Method | Route | Purpose |
|---|---|---|
| POST | `/api/session/start` | `{ cardNumber }` → session |
| POST | `/api/session/{id}/pin` | `{ pin }` → accepted / attempts left / card retained |
| GET | `/api/session/{id}/balance` | balance inquiry |
| POST | `/api/session/{id}/withdraw` | `{ amount }` → validated, dispensed with the note mix |
| POST | `/api/session/{id}/deposit` | `{ amount }` → credited (acceptor adds to the cassettes) |
| GET | `/api/session/{id}` | session state |

**Demo scope:** in-memory store, simulated hardware (keypad, cassettes), fictional data. Original code written to illustrate the workflow category — not an employer system, no client data, no live services.
