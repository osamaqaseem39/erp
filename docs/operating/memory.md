# Operating memory

Append-only session notes for agents and humans. Do not rewrite history; add a new dated entry.

---

## 2026-11-20 — WP 2.2 permission-filtered shell DONE

- `can` / `canModule` / `canResource` / `canResourceAction` with camelCase + API base-path matching (UI module ≠ route module).
- AppShell, CommandPalette, Dashboard, ModuleOverview, App routes, ResourcePage create/edit/delete/actions gated.
- Tests: `permissions.test.ts` narrow-role matrix. `npm test` 22 pass; `npm run build` ok. Nested commit `4374d75`.

## 2026-10-21 — WP 2.1 frontend-new coverage DONE

- Refreshed `FRONTEND_NEW_COVERAGE.md` for GL posts, tax writers, GRN/landed-cost/budgets.
- Verified `frontend-new` `npm run build` (tsc -b + vite). Nested commit `1e1acbc`.

## 2026-10-21 — WP 1.7 TaxTransactions + Phase 1 exit PASS

- Added `TaxTransactionService` (idempotent document tax rows; resolves TaxCode by rate/first active).
- Wired Invoice/Bill post and FinanceGap credit/debit memo post. DI registered.
- Tests: TaxTransactionWriteTests. Phase 1 WPs 1.1–1.7 complete.

## 2026-10-21 — WP 1.5 settings toggles DONE

- Confirmed wiring: requireBin, threeWayMatch, allowUnpost, enforceBudget, requireOpenPeriod.
- SMB-safe catalog default: `procurement.threeWayMatch` → false.
- Tests: `SettingsToggleTests` on/off for bin, 3WM, open period; existing Unpost + BudgetLifecycle cover allowUnpost/enforceBudget.

## 2026-10-21 — WP 1.4 single stock writer DONE

- Hardened `StockService` Create/Update/Delete: no free-set of on-hand/reserved; delete only when both zero.
- Quantity moves remain Receive/Issue/Adjust/Reserve/Transfer only. GraphQL Add/Update/Delete follow same rules.
- Tests: `SingleStockWriterTests` (behaviour + Application source probe); GraphQL stock balance tests updated. Wave2 O2C/P2P + MFG/kit still green.

## 2026-10-21 — WP 1.3 transitions + FIX-5/6 DONE

- ExpenseClaim + ProjectTimesheet: `DocumentWorkflow` maps; FIX-6 blocks creator approve.
- QualityCheck Pass/Fail: FIX-6 + transition map.
- LandedCost Post via CanTransition; Draft-only Delete. StockAdjustment Draft-only Delete.
- ProductionOrder Create forces Draft (Released only from SO line); Update ignores Status.
- FinanceGap fund/credit/debit Post via Draft→Posted map; advance apply rejects FullyApplied/Cancelled and sets PartiallyApplied.
- Tests: Fix5Fix6WorkflowTests (ExpenseClaim/Timesheet/LandedCost); ProjectEntityDepth + ManufacturingGaps use separate approver. Wave2 O2C/P2P + Fix5Fix6 green (20). Release build 0 errors.

## 2026-10-21 — WP 1.2 tenant fail-closed DONE

- Applied audit top targets: StockTransfer, ProductionOrder Create, BOM mutations, Report create/schedule/cancel, Brand/Location/Kit/Reservation/CycleCount, Training/Benefits Create, Invoice Void, Payment untenanted overloads → fail-closed, WarehouseController RequireTenantId on all actions.
- WMS putaway/pick + FinanceGap Post* RequireTenant (earlier slice).
- Tests: empty-tenant StockTransfer + Putaway; Wave2 payment asserts use tenanted GetById. Suite green (~555).

## 2026-10-21 — WP 1.1 / 1.6 kill stubs + FinanceGap GL

- Wired 23 former stub report codes in `ModuleReportQueryService` to existing query methods.
- FinanceGap fund/credit/debit memo post creates balanced journals via `IAccountingService` and sets `PostedJournalId` (requires AR/AP defaults for memos; distinct From/To for transfers).
- Added WP 1.7 for TaxTransactions writers. Tests: 553/553.

## 2026-10-21 — WP 0.2 docs honesty

- Flipped BUSINESS_MODULES DI column to Yes for Finance/HRM/Inventory/Procurement/MFG/Projects.
- Unchecked CUSTOMER_DEPTH tracker Finance + Reports; fixed §11 Already have; expense-claim GL DoD marked not yet.
- REPORTS / BACKEND / FEATURES / PRODUCT honesty snapshots refreshed for stub report codes + FinanceGap/JournalService gaps.
- `frontend-new/docs/FRONTEND_NEW_COVERAGE.md` notes expense/gap post without GL + report catalog honesty gap.

## 2026-10-21 — WP 0.1 / 0.3 / 0.4 done (autonomous growth)

- Created integration branch `growth` and WP branch `wp/0.1-inventory-wip`.
- Inventory: Finance/MFG/WMS/Projects schemas are committed + DI-wired; honesty gaps are semantic (finance gap post without GL; ~20 report codes were empty-success; dead `JournalService` Post/Reverse returned true).
- Fixed journal line totals/post: `GetEntriesByJournalIdAsync` no longer `Include`s required Account (INNER JOIN dropped lines without CoA). `MapJournal` prefers entry sums.
- Report stub pack + unknown codes now `NotSupportedException` (no empty success).
- `JournalService.PostAsync`/`ReverseAsync` return false.
- Tests: tenant-aware stock level asserts; stock-transfer approve seeds stock / insufficient fails on approve; serial GraphQL update respects FIX-5 Status ignore.
- Baseline: build 0 errors; **553/553** tests; `frontend-new` build OK.
- Legacy `frontend/` MFG/Reports/CRM WIP **not committed** (WP 0.4) — primary UI remains `frontend-new`.
- Added WP **1.6** (finance gap → GL) and expanded **3.1** for stub report implementation/hide; Phase 0 still needs **0.2** docs honesty.

## 2026-10-21 — Autonomous growth prompt adopted

- Added `docs/operating/AUTONOMOUS_GROWTH_PROMPT.md` (self-driving loop).
- Seeded `GROWTH_PLAN.md` (WPs 0.1–6.2 + phase gates) and `PROGRESS.md` ledger (all TODO).
- Linked from constitution docs table and `AGENT_MASTER_PROMPT.md`.

## 2026-10-20 — Operating playbook adopted

- Created `docs/operating/` (constitution, rules, agent prompt, data model stub, this file).
- Seeded `ERP-FIX-1`…`ERP-FIX-7` for known gaps (soft-delete, dual schema, permissions, no outbox, status DTO, self-approve, in-memory tests).
- Linked product/backend/architecture docs to operating precedence.

## 2026-10-20 — Wave 1–2 workflow enforcement

- Added `ERP.Application/Common/DocumentWorkflow.cs` (transition + same-actor helpers).
- Sales invoice: transition map Draft→Posted|Voided, Posted→Voided; create forces Draft; update ignores Status; delete only Draft; post/void gated.
- Purchase order: transitions + create Draft; update ignores Status; approve requires map + **approver ≠ creator**; reject/cancel gated; GRN receipt uses `ReceiptTransitions`.
- GRN: Draft|Verified→Posted|Cancelled; create Draft; update ignores Status; **self-post allowed** (receiver); post immutability.
- Purchase invoice: Pending|Draft→Approved|Cancelled; create Pending; self-approve blocked; approved immutable for update/delete.
- Controllers: `[PermissionResource]` on sales invoices, PO, GRN, PI, PR.
- Tests: `SalesInvoiceWorkflowTests`, `ProcurementWorkflowTests`; fixed persistence tests for separate Approver. Filter run: 15 passed including Wave2 O2C/P2P glue.
- Follow-ups: SQL-level transition guards; server idempotency store; PR self-approve (ERP-FIX-6) when PR approve is hardened; dated config beyond Settings; external ledger outbox when needed.
