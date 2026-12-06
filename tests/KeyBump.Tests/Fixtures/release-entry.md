## 2.4.0 (2026-12-05)

Retries with a budget per caller, rather than one shared across a node
([decision](docs/decisions/retry-budget-per-caller.md), [guide](docs/retries.md#budgets)).

**Upgrading:**

- **No schema changes, and no change for callers without a budget:** a send without `RetryBudget` retries as
  before.

### Acme.Http
- **`RetryBudget.PerCaller(limit, window)`:** a caller's sends retry at most `limit` times in `window`, counted on the
  node that sent them; a send past the budget fails with `RetryBudgetSpent`, never queued. Budgets are kept in memory
  and reset when the node restarts: a caller that needs one across nodes counts its own. A `window` under a second is
  refused when the client is built (`RetryBudgetWindow`).
