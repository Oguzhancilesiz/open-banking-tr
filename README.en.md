# Open Banking Demo: Account Information Service (.NET 10)

[![CI](https://github.com/Oguzhancilesiz/open-banking-tr/actions/workflows/ci.yml/badge.svg)](https://github.com/Oguzhancilesiz/open-banking-tr/actions/workflows/ci.yml)
[Türkçe](README.md)

A working end-to-end **account information** flow that follows Turkey's open banking standard (**ÖHVPS API 2.0.1**, BKM / Central Bank of Türkiye):

- **Örnek Bank** (ASPSP): a mock bank with consent, strong customer authentication, token, account, balance and transaction APIs.
- **Hesap Cüzdanı** (TPP): a sample app that connects to the bank and shows the accounts the customer chose to share.

> A portfolio and learning project. It is not affiliated with BKM, the Central Bank or any bank, and it is not certified. All customers, accounts and transactions are made up.

![Flow: connect, bank login, one-time password, approval, accounts, transactions](docs/akis.png)

## Run it

You only need Docker:

```bash
docker compose up --build
```

1. Open <http://localhost:5002> and enter the national ID `10000000146`.
2. On the bank page, sign in with customer number `10000001` and password `Demo1234!`. The one-time password is shown on screen because this is a demo.
3. Pick the accounts to share and approve.

| Address | What is there |
| --- | --- |
| <http://localhost:5002> | Hesap Cüzdanı, the TPP app |
| <http://localhost:5001/gkd/giris> | The bank's consent page: see and cancel consents |
| <http://localhost:5001/scalar> | API reference (OpenAPI) |

Two more users share the same password: `10000002` (ID `10000000214`) has only a closed account, and `10000003` (ID `10000000382`) can share the accounts of the company with tax number `1234567890`.

## Flow

```mermaid
sequenceDiagram
    actor C as Customer
    participant T as Hesap Cüzdanı (TPP)
    participant B as Örnek Bank (ASPSP)
    T->>B: client_credentials (gateway token)
    C->>T: Connect my bank
    T->>B: POST /hesap-bilgisi-rizasi (signed)
    B-->>T: 201, consent B, redirect address
    T-->>C: Redirect to the bank
    C->>B: Password + one-time password, account selection
    B-->>C: Redirect back (state, code), consent Y
    C->>T: Callback, state check
    T->>B: POST /erisim-belirteci (code)
    B-->>T: Access and refresh token, consent K
    T->>B: GET /hesaplar, /bakiye, /islemler
```

Consent states: `B` waiting → `Y` authorised → `K` used → `S` ended. Any open state can move to `I` (cancelled) with a reason code.

## Design decisions

**Correctness and concurrency**
- An authorisation code is spent once, even by parallel requests. "One active consent per customer" is enforced by a PostgreSQL advisory lock and by a partial unique index behind it.
- Repeating the same `X-Request-ID` and body within 5 minutes returns the first response without running the operation again.
- The business change, its audit record and the query counter are written in one database transaction. A failed query does not use up the daily limit.
- Timeouts are computed on read, so a late background job never exposes a stale state.

**Security**
- Requests and responses are signed with RS256 (`X-JWS-Signature`) and verified over the exact bytes received. `none` and HS256 are rejected.
- Codes, access tokens and refresh tokens are stored only as SHA-256 hashes. A token is useless to another TPP.
- Customer login has two steps, with account lockout, a per-IP attempt limit and session ID rotation.
- `drmKod` (the OAuth2 `state`) is bound to the browser session, and redirect addresses must match the registered one exactly.
- A database trigger makes the audit trail append-only. Logs contain no personal data.
- No keys in the repository: `scripts/init-secrets.sh` creates them on first start and gives each side only its own private key.

## Structure

```
src/OpenBankingTr.Protocol   Shared language of the standard: contracts, codes, signing, error body
src/OpenBankingTr.Bank       Domain (consent rules), Api, Gateway, Sca (login and approval), Data
src/OpenBankingTr.Tpp        Sample TPP app
tests/                       Unit tests, and integration tests on a real PostgreSQL
```

JSON fields and paths keep the Turkish names defined by the standard.

## Development and tests

You need the .NET 10 SDK and Docker.

```bash
dotnet test                       # starts PostgreSQL in Docker by itself
```

To use an existing server, set `OHVPS_TEST_PG="Host=localhost;Username=postgres;Password=..."`.

To run the apps outside Docker:

```bash
docker compose up -d db && scripts/init-secrets.sh
dotnet run --project src/OpenBankingTr.Bank   # http://localhost:5001
dotnet run --project src/OpenBankingTr.Tpp    # http://localhost:5002
```

The tests cover end-to-end scenarios with both apps running, parallel requests, timeouts, and signature and redirect attacks.

## Scope and limits

- **Not included:** payment initiation, card data (07-09), decoupled authentication, event notifications (and permission 06, which depends on them), mTLS.
- The BKM gateway and the participant registry are mocked inside the bank. The one-time password is shown on screen instead of being sent by SMS.
- Where the standard does not state an HTTP status for an error, the closest one was chosen. All choices are in [`OhvpsErrors.cs`](src/OpenBankingTr.Protocol/OhvpsErrors.cs).
- The sample app keeps tokens in memory. After a restart, cancel the old consent on the bank's consent page and connect again.
- Real use would also need HTTPS, hardware key storage (HSM), real SMS and certification.

Source: [ÖHVPS API principles and rules](https://ohvps.github.io/) (Turkish). License: [MIT](LICENSE).
