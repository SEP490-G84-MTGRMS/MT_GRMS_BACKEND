# Remove POS preorders - 2026-12-05

## Scope
- Removed preorder list tab, create/fulfill modals, local state/handlers, product/customer preloading used only for preorder creation.
- Removed preorder HTTP calls, request contracts, DTO/mappers and dedicated modal CSS.
- Removed POST /api/orders/pre-orders and PUT /api/orders/{id}/fulfill, service interface methods and implementations, and tests for removed operations.
- Kept retail invoices, cancellation, returns, branch authorization and current POS v1 flows.

## Historical data
No schema or database data changes. Existing Orders.DepositAmount is also used by retail payment flows. Historical preorder printing, cancellation/refunds, financial summaries, cashbook/closing rules and return restrictions remain so old transactions retain their meaning. Purchase orders to suppliers are a separate feature and remain unchanged.

## Validation
- Backend solution build: PASS (26 existing warnings).
- Frontend production build: PASS (chunk-size warning).
- Frontend API/helpers/return modal: 18 tests PASS.
- Backend OrdersControllerTests, PosSalesApiV1Tests, PosPrintAndPreOrderUnitsTests: 27 tests PASS, including removed-endpoint assertion.
- Broader backend selection: 66 passed, 64 failed. Two investigated examples fail in existing product branch-catalog guards (OrderService.ExecuteCreateOrderCoreAsync), outside removed methods. Full regression is not green; no unrelated business guards weakened to satisfy old fixtures.
- Browser visual verification was not performed.
