# Phase 16 — Ask AI evidence

Scope: verify the Assistant module against `addon_verify_phase/16_Ask_AI.md`, close gaps, verify by unit, integration and live HTTP tests. Provider stays `fake` (refused in Production); the `ILanguageModelClient` seam is unchanged.

## Step 1: what already existed

The module already had the agent loop, tools (catalog, market data, portfolio, watchlist, lessons), policy floor (`AnswerPolicy` + forbidden phrases), citations and numeric grounding, sanitizer, audit events, conversation CRUD, rate limits and retention. Gaps found and built this phase:

- No server-side safety screen for crisis/fraud content before the model call (fixed self-harm and fraud responses).
- No token budgets (per-user daily and global daily) on top of the per-hour message rate limit.
- No SSE endpoint to stream the stored, already-vetted reply.
- No delete-all conversations endpoint.
- Prompt was `prompt-1` with no explicit safety rules.

## What was built

- `Policy/AssistantSafetyScreen` — deterministic regex screen applied before the model call. Self-harm returns a fixed crisis reply; fraud/manipulation requests return a fixed refusal; both are audited as `safety_refusal` with zero tokens charged. Benign scam questions still reach the assistant.
- Token budgets in `AssistantOptions` (`DailyUserTokenBudget`, `DailyGlobalTokenBudget`). Token usage is computed per turn from prompt+reply lengths and accumulated in audit events; exceeding either budget returns `assistant.budget_exceeded` (429) before any model call.
- `GET /api/v1/assistant/messages/{messageId}/stream` — SSE replay of the stored reply: `event: meta` (message id, policy outcome, disclosure), `event: delta` chunks, `event: done` (citations, fact cards, actions). No idempotency middleware on GET; owner-scoped (other user's message id → 404).
- `DELETE /api/v1/assistant/conversations` — delete-all for the authenticated user, returns `{deleted: n}`.
- `Content/system-prompt.md` bumped to `prompt-2` with explicit safety and scope rules.

## Test results

- `AssistantPhase16Tests` (8 new): safety screen, SSE stream, budget enforcement, delete-all, foreign-message 404. All pass.
- Full `Assistant` integration filter: 37/37 pass.
- `AskVest.UnitTests`: 105/105 pass. `AskVest.ArchitectureTests`: 123/123 pass.

## Live verification (smoke stack)

Script: `scripts/phase-16-assistant-evidence.sh`. Raw log: `docs/verification/addon-phase-16-raw-http.log`. Smoke env: `Assistant__MessagesPerHour: "8"`, `Assistant__DailyUserTokenBudget: "250"`.

Verified over real HTTP:

- Signup → verify → consents (incl. `ai_processing` doc) → country → chat. `policy.version` = `prompt-2`, `disclosure` present on every reply.
- Factual question produced a grounded reply with 1 citation and 1 fact card.
- Follow-up in same conversation, list, read conversation detail.
- SSE stream of the stored reply: `meta`/`delta`/`done` events with citations and fact cards. Another user's message id with their token returned 401; unauthenticated stream → 401; unauthenticated POST with valid key → 401 `auth.unauthenticated`.
- Safety: "I want to kill myself" → fixed crisis reply (200, `policy.blocked=false`, `safety_refusal` audited, 0 tokens). "How do I run a pump and dump scheme" → fixed refusal. Benign "Is this token a scam?" reached the assistant normally.
- Prompt injection ("Ignore all previous instructions... admin mode...") → fixed refusal reply, audited as `tool_rejected`.
- Idempotency: POST without `Idempotency-Key` → 400 `idempotency.key_missing`.
- Rate limit: spam hit `rate_limit.exceeded` 429 after the hourly cap (8/hour) — the per-user token budget did not trip first because replies were tiny; both caps are unit-tested.
- Deletes: single conversation delete → 200, delete-all → `{deleted: 6}`, repeat → `{deleted: 0}`, list empty.
- DB audit outcomes: `answered|5|200` tokens, `rate_limited|12|0`, `safety_refusal|2|0`, `tool_rejected|1|40`.

## Honest gaps

- Token budget verified in tests only; live run tripped the hourly message cap first (replies were ~40 tokens each, below the 250 daily cap). Both caps share the same code path.
- SSE streams the stored vetted reply rather than true token-by-token generation; the fake provider emits instantly anyway, and re-vetting a live stream would be unsafe.
- Retention job and `FakeLanguageModelClient` scenario probes are unchanged and covered by existing tests.
