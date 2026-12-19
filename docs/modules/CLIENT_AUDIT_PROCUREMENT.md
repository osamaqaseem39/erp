# Client audit — procurement controls (Khyber Chemical / Parley Cosmetics)

Last updated: 2026-12-19

The client supplied an audit pack: *Enterprise Resource Planning Forms Sheet* (30 forms) and the
*Khyber Chemical ERP Procurement Flowchart*. This page records how each form maps to the ERP, which
rules are enforced, and what is still open.

## Approach (user decision, 2026-12-18)

- Built in the core ERP, not a fork. Any tenant can use the screens.
- The strict client gates sit behind **per-company settings, default off**, so other tenants keep
  today's behaviour.
- Delivered in phases: Receiving & QC → Vendor selection → PO controls → Payables (finance) → Planning.

## Control principles from the flowchart

| Principle | Where it is enforced | Setting |
|---|---|---|
| No PO before vendor and sample approval | `PurchaseOrderService.ApproveAsync` and the last approval level → `VendorSelectionService.EnsurePoMayIssueAsync` | `procurement.vendorApprovalGate` |
| PO issued only through the approval hierarchy | `PoControlService.EnsureDirectApproveAllowedAsync`; final level issues the PO | `procurement.poControls` |
| No stock release before QC disposition and GRN | `GoodsReceiptNoteService.ApproveAsync` → `ReceivingQcService.EnsureGrnMayPostAsync` | `procurement.incomingQcGate` |
| No payment before 3-way match | `PayablesService` vouchers need a finance-approved match; `PaymentService.ApplyPaymentToBillAsync` → `PayableGate` refuses paying a supplier-invoice bill outside a voucher | `procurement.matchBeforePayment` |

All four new settings are in Settings → Procurement and default to `false`. The older `procurement.threeWayMatch` (block purchase invoice approval on variance) still exists separately.

## Form-by-form map

| # | Client form | ERP screen (portal) | Status |
|---|---|---|---|
| 1 | Sales Forecast | Manufacturing → Planning → Sales forecasts | Phase 5 |
| 2 | Demand Forecast | Planning → Demand forecasts | Phase 5 |
| 3 | Production Plan | Planning → Production plans (+ Material requirement report) | Phase 5 |
| 4 | Purchase Requisition | Sourcing → Purchase requisitions | Existing |
| 5 | RFQ & Sample Request | Sourcing → Requests for quotation | Existing (sample request is captured on the quotation & sample record) |
| 6 | Quote & Sample Receipt | Vendor selection → Quotations & samples | Phase 2 |
| 7 | Sample to Quality | Quotations & samples → *Send to QC* | Phase 2 |
| 8 | Sample QC Decision | Quotations & samples → *Approve / Conditional / Reject* | Phase 2 |
| 9 | Vendor Criteria | Vendor scorecards (client weights) | Phase 2 |
| 10 | Bid Comparison | Vendor selection → Bid comparison | Phase 2 |
| 11 | Vendor Scorecard | Vendor selection → Vendor scorecards | Phase 2 |
| 12 | PO Register | Purchasing → Purchase orders | Phase 3 (fields added) |
| 13 | PO Line Items | Purchase order lines | Phase 3 (fields added) |
| 14 | PO Delivery Schedule | PO controls → Delivery schedules | Phase 3 |
| 15 | PO Approval Workflow | PO controls → PO approvals | Phase 3 |
| 16 | Packaging PO | Purchase order → *Print PDF* (packaging layout) | Phase 3 |
| 17 | Chemical PO | Purchase order → *Print PDF* (chemical layout) | Phase 3 |
| 18 | PO Conversion | PO controls → PR / quote to PO | Phase 3 |
| 19 | PO Print Form | Purchase order → *Print PDF* | Phase 3 |
| 20 | PO Send to Vendor | PO controls → Send PO to vendor | Phase 3 (record only, no email) |
| 21 | Gate Pass | Receiving & QC → Inward gate passes | Phase 1 |
| 22 | Supply Arrival | Gate pass → *Record arrival* | Phase 1 |
| 23 | Quarantine Store | Receiving & QC → Quarantine | Phase 1 |
| 24 | Packaging Quality Parameters | Receiving & QC → QC parameters | Phase 1 (client's 18 rows seeded) |
| 25 | Chemical QC Parameters | Receiving & QC → QC parameters | Phase 1 (client sheet was blank; 7 suggested rows) |
| 26 | QA QC Chemical | Receiving & QC → Incoming inspections | Phase 1 |
| 27 | QA QC Packaging | Receiving & QC → Incoming inspections | Phase 1 |
| 28 | Warehouse Transfer | Receiving & QC → Warehouse transfers (opened by QA release) | Phase 1b |
| 29 | Goods Receipt Note (GRN) | Purchasing → Goods receipts (raised by QA release) | Existing + Phase 1 link |
| 30 | Supplier Invoice | Purchasing → Purchase invoices (register fields + status) | Existing + Phase 4 |
| 31 | 3-Way Matching | Payables → 3-way matches | Phase 4 |
| 32 | Accounts Payment | Payables → Payment vouchers | Phase 4 |

Dropdown values (PO types, schedule types, delivery types, confirmations, dispatch methods,
acknowledgements, approval roles) are copied from the workbook's data validations.

## Phase 1 — Receiving & incoming QC

Flow: **gate pass** (needs an issued PO; lines default to the PO's open lines) → **arrival** (short /
excess computed) → **quarantine** (one receipt per line) → **incoming inspection** (pre-filled from the
QC parameter library) → **decision** → **QA release** → draft **GRN** with `QuarantineReceiptId` and
the PO unit price → **warehouse transfer** (form 28) → GRN posts.

- Approve needs every line tested (Pass / Fail), no failed *Critical* parameter, and documents
  verified (COA / SDS / TDS) for chemicals.
- With `procurement.incomingQcGate` on, a GRN can only be approved if it came from a QA release
  **and** the warehouse has confirmed that lot's putaway.
- **Warehouse transfer (QA release & warehouse putaway, form 28)**: QA release opens one (number WT…,
  *Pending*) with the form's fields — quarantine receipt, PO, item, category, QA/QC decision ref (the
  inspection), approved / rejected qty, destination warehouse and bin, issued by quarantine (from the
  release, default the releasing user). The warehouse **confirms putaway** (received by, bin actually
  used — must be in the destination warehouse, transfer date) → *Put Away*; the confirming user can't
  be the issuer. Stock ledger ref = the GRN once it is posted (GRN posting is what puts the quantity on
  the stock ledger). Lots released before this existed can get a transfer via create (one per lot).
- API: `api/procurement/gate-passes`, `quarantine`, `qc-parameters`, `incoming-inspections`,
  `warehouse-transfers` (`/{id}/confirm`).
- Code: `ReceivingQcService`, `ReceivingQcController`, `Schemas/20261218_Receiving_QC.sql`,
  `Schemas/20261224_Warehouse_Putaway.sql`.
- Tests: `ERP.Tests/Procurement/ReceivingQcTests.cs`.

## Phase 2 — Vendor selection

- **Quotation & sample**: one record per vendor and item (price, freight, MOQ, lead time, validity,
  sample, TDS / COA / SDS, Pass / Fail tests). Send to QC → Approved / Conditional (CAPA ref) / Rejected.
  Approval needs every test passed, and documents for chemicals.
- **Scorecard**: client weights Quality 30, Commercial 20, Delivery 15, Technical 10, Capacity 10,
  Compliance 5, Service 5, Risk 5 (scores 1–5, total out of 100) and three mandatory gates (Quality,
  Capacity, Compliance). Submit → approve / reject; the preparer can't approve.
- **Bid comparison**: GREEN only with an approved sample, an approved scorecard, passing gates and a
  valid quote; ranked by evaluated cost per RFQ and item. Selecting a bid that isn't rank 1 needs a
  reason.
- With `procurement.vendorApprovalGate` on, a PO can't be issued unless the vendor has an approved
  scorecard and an approved sample for every item.
- API: `api/procurement/supplier-samples`, `vendor-evaluations`, `bid-comparison`.
- Code: `VendorSelectionService`, `VendorSelectionController`, `Schemas/20261219_Vendor_Selection.sql`.
- Tests: `ERP.Tests/Procurement/VendorSelectionTests.cs`.

## Phase 3 — PO controls

- **PO header**: PO type (Registered / Unregistered), material category (Chemical / Packaging), vendor
  tax status, linked PR, schedule type and period, ship-to, tax applicable, advance %, approval status.
  **Lines**: specification / grade, origin, brand, packing, batch weight, required date, QC required.
- **Approval hierarchy** (submit from the PO): 1 Requesting department, 2 Procurement manager, 3 HOD,
  4 Finance manager, 5 Authorized signatory / CEO, 6 Tax / compliance (registered POs only; *Not
  Required* otherwise). Levels are decided in order. Return and reject need a reason. Return sends the
  PO back to draft, and resubmitting starts a new round (history kept). Approval at the last level issues
  the PO, and the vendor gate still applies. A PO waiting in the hierarchy can't be edited.
- **Submission rules**: lines present, PO type and material category set, no chemical + packaging mix,
  and when the schedule type isn't one-time, schedule lines must equal the ordered quantity per item.
- **Delivery schedule**: per item, capped at the ordered quantity. Status is derived (Planned / Confirmed
  / Partially Delivered / Delivered / Delayed); *Cancelled* is set by the user.
- **Conversion**: an approved PR (vendor chosen) or a quotation selected in the bid comparison →
  draft PO. All selected quotations of the same vendor on the same RFQ go on one PO. Every attempt is
  logged; blocked attempts record the reason. A PR becomes `ConvertedToPO`.
- **Send to vendor**: only for issued POs. Draft → *Mark as sent* → acknowledgement (Acknowledged /
  with changes → Acknowledged; Rejected / No response → Follow-up Required).
- **Print**: `GET api/core/prints/purchase-orders/{id}` uses the chemical or packaging layout (client
  terms, approval trail, signature blocks; chemical adds Technical / QA approval).
- API: `POST api/procurement/purchase-orders/{id}/submit-approval`, `po-approvals` (`/{id}/decide`),
  `po-delivery-schedules`, `po-conversions`, `po-dispatches` (`/{id}/send`, `/{id}/acknowledge`).
- Code: `PoControlService`, `PoControlsController`, `Schemas/20261220_PO_Controls.sql`.
- Tests: `ERP.Tests/Procurement/PoControlTests.cs`; frontend `src/__tests__/poControls.test.ts`.

## Phase 4 — Payables (supplier invoice register, 3-way match, payment voucher)

- **Supplier invoice register**: purchase invoices gain GRN link, freight / other, withholding tax,
  payment terms, received by, attachment ref and remarks. Freight is added to the invoice total (and the
  AP bill); withholding is deducted at payment (`NetPayable` = total − withholding). The register status
  shown is derived: Received → Under Verification / On Hold → Matched / Mismatch → Approved for Payment
  → Partially Paid / Paid (or Cancelled).
- **3-way match** (run per supplier invoice; needs a linked PO): compares invoice lines with the PO and
  with posted GRNs (or the one GRN linked on the invoice), using the existing tolerance setting
  `procurement.threeWayMatchTolerancePercent` (default 2%). Qty passes when the invoiced qty is not
  above the received qty or the ordered qty (partial invoices pass); price passes within tolerance of the
  PO price; tax passes within tolerance of the PO tax for the invoiced qty (Not Applicable when both are
  zero). Documents complete is entered by the checker. All pass → **MATCHED**, otherwise **HOLD** with the
  exceptions listed. Amounts are at PO price, before tax and freight. Finance approval by someone other
  than the checker: Approved / Rejected / Returned for Clarification; approving a HOLD needs a resolution.
  Re-running supersedes earlier unapproved matches; an approved match can't be re-run.
- **Payment voucher**: only for an approved invoice with an open AP bill; one open voucher per invoice.
  Approved payable defaults to the bill balance, withholding to the invoice's; net = payable − advance −
  withholding. With `procurement.matchBeforePayment` on, a voucher waits in *Pending Match* until the
  match is approved. Prepared → checked (not the preparer) → authorized (neither preparer nor checker)
  → paid. Paying creates a completed supplier payment of the **net** amount through the existing payments
  engine (posts Dr AP / Cr bank or cash), in the same transaction. Withholding tax on the voucher is
  posted at the same time as Dr AP / Cr *Withholding tax payable* (account purpose
  `WithholdingTaxPayable`, default account 2130) and settles that part of the AP bill, so a full voucher
  leaves the bill and invoice *Paid*. Hold (with reason) / release and reject
  (with reason) are available until paid.
- API: `api/procurement/three-way-matches` (`/{id}/decide`), `api/procurement/payment-vouchers`
  (`/{id}/check`, `/authorize`, `/hold`, `/release`, `/reject`, `/pay`).
- Code: `PayablesService`, `PayableGate`, `PayablesController`, `Schemas/20261221_Payables_Controls.sql`, `Schemas/20261222_Withholding_Tax_Purpose.sql` (maps 2130 for existing tenants).
- Tests: `ERP.Tests/Procurement/PayablesTests.cs`.

## Phase 5 — Planning (sales forecast, demand forecast, 3-month production plan)

No setting: these are new screens and change nothing existing. Each document is Draft → Submitted →
Approved (by someone other than the preparer) or Returned (with a reason, editable again); only Draft /
Returned documents can be edited or deleted, and a used source can't be deleted.

- **Sales forecast** (form 1): month 1 and SKU lines with pack size, UOM (defaults to the item's), months
  1-3 and expected growth %. Owner and prepared date on the header.
- **Demand forecast** (form 2): created by *generating* it.
  - *Sales Forecast* method: copies an approved sales forecast's months × (1 + growth %); base month
    sales is the average posted sales of the previous months (default 3).
  - *Sales History* method: base month sales = average quantity on posted sales invoices (not Draft /
    Voided / Cancelled) over the previous N months; month n = base × (1 + growth %)ⁿ.
  - Items sub category comes from the item category. Lines are editable afterwards; a line with
    months left at 0 is projected from base and growth.
- **Production plan** (form 3): generated from an approved demand forecast. Opening stock = stock
  balances of the item; target closing stock = item reorder level, or *cover months* × next month's
  demand. Net production = max(0, demand + target closing − opening) and each month's closing carries
  forward. Recalculated on every save; production line / machine per SKU.
- **Material requirement** (feeds form 4): explodes the plan's net production through each finished
  good's active BOM (default first; quantity per × (1 + scrap %)), less stock on hand and open PO
  quantity (Issued / PartiallyReceived, ordered − received). Finished goods without an active BOM are
  listed. *Raise purchase requisition* creates one draft PR for the net requirement (required-by =
  first month needed; line notes carry required / stock / open PO), once per approved plan.
- API: `api/manufacturing/sales-forecasts`, `demand-forecasts` (`/generate`), `production-plans`
  (`/generate`, `/{id}/materials`, `/{id}/requisition`), each with `/{id}/submit` and `/{id}/decide`;
  report `api/manufacturing/material-requirements?productionPlanId=`.
- Code: `PlanningService`, `PlanningController`, `Schemas/20261223_Planning.sql`; sequences SF / DF / PP.
- Tests: `ERP.Tests/Manufacturing/PlanningTests.cs`.

## Assumptions to confirm with the client

| Item | What we did | Why |
|---|---|---|
| Scorecard bands | 85+ Preferred, 70+ Approved, 55+ Conditional, below that Not Approved | Sheet gives weights and gates, no bands |
| Evaluated cost | unit price × RFQ quantity (else 1) + freight; no tax or duty | Quotation form has no tax / duty fields |
| Approval separation | Creator can't decide levels 2–6; one person per level 2–6 | Sheet lists roles only |
| Chemical QC parameters | 7 suggested defaults | Client sheet was blank |
| Chemical / packaging mix check | Uses item category name and the item's sample material type | Items carry no chemical / packaging flag |
| PO dispatch | Records the send; does not email | No email integration requested yet |
| Match amounts | PO / GRN / invoice amounts compared at PO price, before tax and freight; freight isn't on the PO | Client form doesn't say how freight is matched |
| Voucher separation | Preparer, checker and authorizer must be three different people | Client form has three signature roles |
| Putaway before GRN | With the QC gate on, the GRN posts only after the warehouse confirms the putaway; stock enters the ledger at GRN posting | Flowchart orders QA release → warehouse transfer → GRN |
| Planning approval | One approval step per planning document, by someone other than the preparer | Forms have a status column but no approval levels |
| Target closing stock | Item reorder level, or months of next month's demand ("cover months") | Form has the column but no rule |
| Demand from sales history | Average posted invoice quantity over the previous 3 months (changeable) × growth, compounded per month | Form lists "Forecast Method" without defining it |
| Material requirement | Active BOM (default first) with scrap %; open PO = Issued / Partially received, ordered − received | PR form has stock on hand / open PO / net requirement columns |

## Still open

- Client tenants: on 2026-12-19 two tenants were created on live, **Khyber Chemical** and **Parley Cosmetics** (manufacturing, Pakistan, PKR, FY 2026-27 July-June), each with company, built-in roles and all four procurement settings on. They have placeholder domains (`khyber-chemical.local`, `parley-cosmetics.local`) and no users yet: a platform admin opens them from Tenants, and real domains and the client's admin users are still to be set. The four settings are also on for TEST Company (test-qa.tekvers.com) for demos.
- Live walkthrough (2026-12-19, Khyber Chemical, six dummy `*@khyber-chemical.local` users with the Administrator role): one chemical PO for 100 kg, from vendor selection to payment, through the API with every gate on. Every control blocked when skipped: direct PO approve; PO creator approving level 2; issue at level 6 with no approved vendor evaluation or sample; scorecard self-approval; QA release before the QC decision; GRN post before putaway; putaway confirmed by its issuer; paying the AP bill outside a voucher; match self-approval; voucher check by its preparer, authorize by its checker, pay before authorization. The happy path ended with the PO issued, the GRN posted after putaway (WT "Put Away"), the 3-way match approved and the voucher paid (net 24,000 + 1,000 WHT; AP bill Paid). Two findings:
  - A new tenant has no chart of accounts, so approving a supplier invoice fails with "No account is mapped for 'AccountsPayable'" until Finance runs *Seed default chart of accounts* (`POST api/finance/accounting/chart-of-accounts/seed-defaults`). Done for Khyber Chemical during the walkthrough and for Parley Cosmetics afterwards. Since then tenant setup seeds the standard chart (digit-only codes) automatically, and account codes must be digits only.
  - Bug, fixed: creating a GRN by hand (outside QA release) always failed with a foreign-key error, because a line saved on its own left its `GoodsReceiptNoteId` key empty. `GoodsReceiptNoteDetailRepository.CreateAsync` now fills it.
- Browser QA round 1 (2026-12-19, Claude in Chrome, prompt 1 of the QA plan) found: (a) the portal hid every hyphenated action (Submit for approval, Send to QC, ...) from users without a wildcard permission, because it checked `submit-approval` while the API grants `submitApproval`; (b) the portal replaced the server's 403/409 message with a generic one, so "You created this purchase order, so another user must approve it" read as "You don't have permission to do that"; (c) a vendor saved without address line 2 failed, and contact person / local name were dropped on save. All three fixed. Open: the vendor form's Vendor type isn't stored (no column), and a PO's expected delivery date isn't taken from its schedule lines.
