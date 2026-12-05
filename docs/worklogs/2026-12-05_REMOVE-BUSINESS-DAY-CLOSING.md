# Remove business-day closing - 2026-12-05

## Behavior
- Owner shiftless cash sales keep posting directly to the branch Safe.
- Employee cash flows post through ShiftCashbookPoster when the owner confirms handover; force-close by the owner also posts immediately.
- Confirmed bank receipts keep posting on payment confirmation/webhook. Handover does not credit them again.
- Handover approval and force-close now execute ledger writes and shift posting status in one serializable transaction. Repeated confirmed handover is rejected before posting again.
- No daily settlement or locked-business-day prerequisite remains for sales, opening shifts, cash-drop confirmation, or returns. BusinessDate remains a reporting attribute.

## Removed
BusinessDayClosing entity, configuration, active model mapping, repository, service/interfaces/validators/DTOs/controller, DI registrations, owner daily settlement endpoints/methods/contracts, daily closing UI/API/types and dead settlement helper.
The cashbook no longer embeds PosShiftPage for daily closing. Normal employee close/handover/force-close workflows remain.

## Data
No database migration was applied and no historical records were deleted. Historical BusinessDayClosings and nullable closing-reference columns may remain physically in existing databases, but are no longer mapped or used by application code. Existing cashbook entries and audit hashes remain intact. Startup SQL no longer recreates the retired closing table. Old migrations remain unchanged as history.

## Verification
- Backend solution build passed (existing warnings).
- Frontend production build passed (existing chunk-size warning).
- 119 backend tests passed: PendingPaymentAndShiftCashbookTests, ShiftManagementServiceTests, ShiftsControllerTests, PosSalesApiV1Tests, OrdersControllerTests. Includes duplicate handover posting protection and removed settlement endpoint assertions.
- 18 frontend tests passed: cashbookStandardization, posOrderApi, posOrderRefactorHelpers. Cashbook test asserts daily closing button is absent.
- Tests for deleted closing behavior were removed; existing owner-sale tests no longer invoke a separate daily settlement.
- Full system regression, real PostgreSQL concurrency and browser visual verification were not performed.
