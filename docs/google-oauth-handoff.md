# Google sign-in: bound OAuth flow and handoff exchange

Replaces the legacy flow that redirected to the frontend with a JWT in the URL (`/auth/callback?token=…`)
and accepted raw Google codes on `POST /auth/google/verify`. Both are removed.

Routes below are relative to the API root (the controller route is `auth/…`; deployments that expose the API
under `/api` see `/api/auth/…`). Every `/auth/*` response carries `Cache-Control: no-store` and `Pragma: no-cache`.

## 1. Start — `GET /auth/google/start`

Query: `state`, `code_challenge`, `code_challenge_method=S256`.

| Param | Rule |
|---|---|
| `state` | base64url `[A-Za-z0-9_-]`, 43–128 chars (frontend transaction state) |
| `code_challenge` | base64url(SHA-256(handoff verifier)), exactly 43 chars |
| `code_challenge_method` | exactly `S256` |

Duplicate or invalid parameters → `400 {"error":"invalid_request"}`, no redirect.

On success the server stores an OAuth transaction (table `oauth_transactions`, 5 min expiry) holding the frontend
state, handoff challenge, provider `google`, SHA-256 of a fresh provider state, SHA-256 of an OIDC nonce, and a
Google PKCE verifier, then `302`s to Google with the provider state, `code_challenge` (S256), `nonce` and the
unchanged redirect URI `{Authentication:Google:CallbackUri}/auth/google/callback`.

Rate limited per client IP (`RateLimiting:AuthStartPerMinute`, default 20) → `429`.

## 2. Google callback — `GET /auth/google/callback?code=…&state=…`

- The transaction is looked up by hashed provider state and consumed atomically (also when Google returns `error`).
- Code is exchanged with Google using the stored PKCE verifier; the ID token is validated (signature, issuer,
  audience, expiry via `GoogleJsonWebSignature`) and its `nonce` must match; the email must be verified.
- Existing user rules are unchanged: unknown emails create an inactive organizer; inactive users cannot sign in.
- Success: an opaque handoff code (32 random bytes, base64url) is created; only its SHA-256 is stored, bound to the
  transaction (frontend state, handoff challenge, provider, user), valid 60 s, single use.
  Redirect: `{Frontend:Url}/auth/callback?code=<handoff>&state=<frontend state>`.
- Failure: `{Frontend:Url}/auth/callback?error=<code>` with `access_denied`, `account_inactive` or `auth_failed`.
  Redirects never contain tokens or exception text.

## 3. Exchange — `POST /auth/google/exchange`

Body: `{ "code": "<handoff code>", "state": "<frontend state>", "verifier": "<handoff verifier>" }`

The code is consumed atomically (conditional `UPDATE … WHERE HandoffConsumedAt IS NULL`) on the first attempt,
then expiry, provider, state and `base64url(SHA-256(verifier)) == code_challenge` are checked (constant time).
Any failed attempt burns the code; concurrent attempts yield at most one success.

- `200`: `{ "token", "expiresAt", "user" }` (same shape as before; the session is only issued here).
- `400 {"error":"invalid_grant"}` for any failure (missing/malformed fields, unknown/expired/used code, wrong
  state/verifier/provider, user no longer active). Only sanitized reason codes are logged.
- Rate limited per client IP (`RateLimiting:AuthExchangePerMinute`, default 20) → `429`.
- Google authorization codes are never accepted here.

## Operations

- Migration: `AddOAuthTransactions`. Expired rows older than one hour are purged opportunistically on start.
- Rate limiting keys on `RemoteIpAddress`. Behind a reverse proxy configure `ForwardedHeaders` with known proxies,
  otherwise all clients share one bucket.
- Application request logging records the path only. Make sure reverse-proxy/CDN access logs also redact
  query strings for `/auth/google/callback` and the frontend `/auth/callback`.
