# ERP Growth Progress

Last updated: 2026-11-20  
Integration branch: `growth`  
Current WP: **2.3** (next)  

## Summary (written at the end)

_In progress. Phase 0–1 PASS. WP 2.1–2.2 DONE. Next: 2.3 real dashboard KPIs._

## Work packages

| WP | Title | Phase | Status | Depends | Commits | Evidence | Notes / Blocker + human action |
|----|-------|-------|--------|---------|---------|----------|--------------------------------|
| 0.1 | Inventory and finish WIP gap slices | 0 | DONE | — | `7e45bfa` | Inventory: schemas DI-wired; journal Include fix; report stubs throw; JournalService post/reverse return false; Wave2 P2P/O2C green | Follow-ups: 1.6 GL for finance gap posts; 3.1 implement/hide stub report codes |
| 0.2 | Documentation honesty pass | 0 | DONE | 0.1 | *(this WP)* | Aligned BUSINESS_MODULES DI, FEATURES, PRODUCT/BACKEND/REPORTS/CUSTOMER_DEPTH trackers, FRONTEND_NEW_COVERAGE | No “complete” claims for FinanceGap GL or all report codes |
| 0.3 | Baseline green | 0 | DONE | — | `7e45bfa` | `dotnet build` 0 err; `dotnet test` 553 passed; `frontend-new` `npm run build` ok (tsc -b + vite; no separate lint/typecheck scripts) | Initial baseline had 10 fails — fixed in 0.1 |
| 0.4 | Legacy frontend WIP disposition | 0 | DONE | 0.1 | — | Uncommitted `frontend/` MFG/Reports/CRM left out of commits | Discard for product path; `frontend-new` already covers MFG/reports |
| 1.1 | Kill stubs on public REST | 1 | DONE | 0.3 | *(wp/1.1)* | Wired 23 report query methods; FinanceGap post→GL | Overlaps 1.6 |
| 1.2 | Tenant fail-closed audit | 1 | DONE | 1.1 | *(wp/1.2)* | Empty-tenant guards on StockTransfer/PO/BOM/Reports/Brand/Location/Kit/Reservation/CycleCount/Training/Benefits; Payment untenanted overloads fail-closed; WarehouseController RequireTenantId; tests updated | Audit: [Tenant fail-closed gap audit](4d5f759b-703e-4622-b0e2-15eec1a993f0) |
| 1.3 | Transition maps + FIX-5 / FIX-6 | 1 | DONE | 1.1 | *(wp/1.3)* | ExpenseClaim/Timesheet DocumentWorkflow+FIX-6; QC FIX-6; LandedCost/StockAdj Draft-only delete; PO create Draft+ignore Status; FinanceGap CanTransition + advance apply gates; Fix5Fix6WorkflowTests + Wave2 green | DispatchAdvice already complete |
| 1.4 | Single stock writer | 1 | DONE | 1.1 | *(wp/1.4)* | Create forces 0 qty; Update ignores free-set; Delete only empty buckets; source probe + SingleStockWriterTests; Wave2/MFG/kit green | MFG/GRN/DA/WMS already via IStockService |
| 1.5 | Settings toggles | 1 | DONE | 1.3 | *(wp/1.5)* | Catalog SMB defaults (threeWayMatch=false); SettingsToggleTests for requireBin/3WM/requireOpenPeriod; Unpost+enforceBudget already covered | |
| 1.6 | Finance gap post → real GL | 1 | DONE | 1.1 | *(with 1.1)* | Fund/credit/debit memo set `PostedJournalId` via AccountingService | |
| 1.7 | TaxTransactions write path | 1 | DONE | 1.6 | *(wp/1.7)* | TaxTransactionService on Invoice/Bill post + credit/debit memos; TAX_SUMMARY has writers; TaxTransactionWriteTests | |
| 2.1 | frontend-new resource coverage | 2 | DONE | 1.1 | *(wp/2.1)* | Coverage honesty refresh; `npm run build` ok; registry already has GRN/landed/memos/budgets | Low gaps: payroll payslip, 2FA UI |
| 2.2 | Permission-filtered shell | 2 | DONE | 2.1 | `4374d75` (frontend-new) | permissions.test.ts matrix; shell/nav/cmd/actions gated; build+22 tests | camelCase + API base-path match |
| 2.3 | Real dashboard KPIs | 2 | TODO | 2.1 | | | |
| 3.1 | Reports catalog honesty | 3 | TODO | 1.1 | | | Includes implementing/hiding NotSupported stub codes |
| 3.2 | Exports & schedule worker | 3 | TODO | 3.1 | | | |
| 3.3 | Document print pack | 3 | TODO | 3.1 | | | |
| 4.1 | O2C depth automated | 4 | TODO | 1.4, 2.1 | | | |
| 4.2 | P2P depth automated | 4 | TODO | 1.4, 2.1 | | | |
| 4.3 | MFG / Projects / HR smoke | 4 | TODO | 1.4 | | | |
| 4.4 | GL depth | 4 | TODO | 1.5 | | | |
| 5.1 | Local scratch full smoke | 5 | TODO | 4.1–4.4 | | | |
| 5.2 | Go-live evidence pack | 5 | TODO | 5.1 | | | |
| 5.3 | Staging apply + human sign-off | 5 | TODO | 5.2 | | | Likely BLOCKED for human |
| 6.1 | SaaS billing (optional) | 6 | TODO | 5.1 | | | Mark N/A if deferred |
| 6.2 | GraphQL parity (finished REST) | 6 | TODO | 5.1 | | | |

Status values: `TODO` · `IN_PROGRESS` · `DONE` · `BLOCKED` · `N/A`

## Client work (outside the growth plan)

| Item | Status | Commits (backend / frontend-new) | Evidence | Notes |
|------|--------|----------------------------------|----------|-------|
| Client audit P1: receiving & incoming QC | DONE 2026-12-19 | `2f8f7d2`…`1d458d7` / `aa7af0c` | `ReceivingQcTests` (7); backend 738/738; live tables + 401 on endpoints | [CLIENT_AUDIT_PROCUREMENT.md](../modules/CLIENT_AUDIT_PROCUREMENT.md) |
| Client audit P2: vendor selection | DONE 2026-12-19 | `49367dc` / `50ecf98` | `VendorSelectionTests` (5); backend 743/743; frontend 56/56 | Score bands and evaluated cost are assumptions |
| Client audit P3: PO controls | DONE 2026-12-19 | `61d18ad` (live as merge `7d4ce40`) / `eb5fc94` (live as `33003ed`) | `PoControlTests` (7); backend 762/762; frontend 59/59 | Approval separation and no-email dispatch to confirm |
| Client audit P4: payables (invoice register, 3-way match, payment voucher) | DONE 2026-12-19 | *(this commit)* | `PayablesTests` (7); backend 769/769 | Voucher pays net; WHT posted (see next row) |
| Client audit P4b: withholding tax posting (Dr AP / Cr WHT payable) | DONE 2026-12-19 | b72249e | `PayablesTests`, `DocumentPostingTests`; backend 789/789 | — |
| Client audit P5: planning (sales / demand forecast, production plan, material requirement → PR) | DONE 2026-12-19 | 590883d | `PlanningTests` (9); backend 798/798; frontend 72/72 | — |
| Client audit P1b: warehouse transfer (QA release & putaway, form 28) | DONE 2026-12-19 | *(this commit)* | `ReceivingQcTests`; backend 836/836; frontend 76/76 | — |

Not verified end to end while logged in on live (no credentials used).

## Phase gates

| Gate | Result | Date | Evidence |
|------|--------|------|----------|
| Phase 0 exit | PASS | 2026-10-21 | WIP inventoried + honesty fixes (`7e45bfa`); docs aligned (`dedb9b9`); baseline 553/553 + frontend-new build; follow-ups tracked as 1.6 / 3.1 |
| Phase 1 exit | PASS | 2026-10-21 | WPs 1.1–1.7 DONE; Wave2 O2C/P2P + settings/stock/tax probes green |
| Phase 2 exit | — | | |
| Phase 3 exit | — | | |
| Phase 4 exit | — | | |
| Phase 5 exit | — | | |
| Phase 6 exit | — | | |

## Regression probes (re-run on every verify)

- Cross-tenant read/write on a mutating API → must be 404/403 (fail-closed)
- Low-privilege user hitting admin/finance post → must be 403
- Posted SI/PI/Journal update/delete → must fail; void/reverse only
- Free `Status` on update DTO for transition-managed docs → ignored or 400
- Document creator as final approver → must be 403 (ERP-FIX-6)
- Stock movement bypassing Inventory service → must not exist / must fail review
- O2C happy path test → green (`Wave2O2C*`)
- P2P happy path test → green (`Wave2P2PGlueTests`)
- Journal entry totals with missing CoA masters → must still balance/post (`Wave3JournalTests`)
- Unimplemented report catalog codes → must not empty-succeed (`ModuleReportQueryService` throws)
- `procurement.incomingQcGate` on → GRN not from QA release must not approve (`ReceivingQcTests`)
- `procurement.vendorApprovalGate` on → PO without approved scorecard + sample must not issue (`VendorSelectionTests`)
- `procurement.poControls` on → plain PO approve refused; hierarchy in order, creator not on levels 2–6 (`PoControlTests`)
- `procurement.matchBeforePayment` on → supplier-invoice bill paid outside a voucher refused; voucher waits for approved match (`PayablesTests`)

_Add a probe for every security or integrity fix as WPs land._

