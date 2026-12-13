# WORKLOG: V31-BUG-01 / V31-BUG-02

- Date: 2026-12-13
- Author: AI Agent
- Type: Bugfix

## Changes
- DbInitializer executes the idempotent DropLoyaltyPointsExpiryMonths SQL before recording migration history, including databases where history already contains the migration. Failure propagates rather than recording success.
- ReturnItemDto adds optional ReturnEntireBatch (default false). The server resolves the remaining base quantity from the original allocation. Existing requests retain strict quantity validation.
- OrderService carries exact base quantities through cumulative limits, refund calculation, stock, returned allocations and COGS. Multiply before dividing to avoid repeating unit fractions in refunds.
- Frontend marks a selected lot maximum as ReturnEntireBatch, calculates refund previews from exact remaining base quantities and widens the lot input from 54px to 84px.
- No new migration; existing UpSql is reused. No unrelated cleanup or business changes.

## Verification
- Backend solution build passed using a separate OutputPath because the running API locks default output DLLs.
- Frontend npm run build passed; existing bundle-size warning remains.
- Regression theory: 2 + 4 base units / conversion rate 6 returns 48,000; prior return leaves 40,000; legacy rounded excess still raises RETURN_BATCH_QUANTITY. All three pass.
- Full suite: unit tests 1901 passed / 10 failed; integration 145 passed / 5 failed / 6 skipped. Unit failures concern tax-code validation, catalog validation, branch activation, HR/RBAC and tenant settings. PostgreSQL probe failures require DB_CONNECTION_STRING.
- PostgreSQL schema repair not exercised against a live database. No running API was stopped or live database manually modified.

## Merge notes
Deploy backend and frontend together to enable exact whole-lot returns. Restart the backend through the normal application startup flow to execute schema repair. Existing working-tree changes were preserved.
