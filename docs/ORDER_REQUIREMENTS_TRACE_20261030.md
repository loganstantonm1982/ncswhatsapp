# Manual orders v1 — Traceability

| ID | Acceptance condition | Implementation | Evidence and state |
| --- | --- | --- | --- |
| ORD-01 | Trusted NCS admin creates immutable customer quote | Orders.cs, OrderRoutes, order_command RPC | SQL/API/contract checks pass; new WPF pending Windows |
| ORD-02 | Exact amount, explicit currency, TEST classification | OrderMoney, bigint fields, required is_test | Precision, classification and mismatch tests pass |
| ORD-03 | Customer sees only own order with private fields redacted | my_orders/my_order RPC + ValidateOwner | Positive/known-ID/role-negative SQL and HTTP tests pass |
| ORD-04 | Full verified payment is linked to order and actor | order_payments, confirm_payment | Exact terms, JWT actor and audit tests pass |
| ORD-05 | One receiving source/reference cannot pay two orders | Unique index and transaction lock | Sequential duplicate/reference normalization checks pass; multi-process load pending |
| ORD-06 | Exactly one subscription grant per order | private fulfilment UUID + grant helper + row lock | Replay, fulfilled/held/new-command cases pass |
| ORD-07 | Payment survives suspension without auto-resume/grant | paid with fulfillment_code and explicit fulfil | Held/resume/explicit grant and unexpected-error rollback tests pass |
| ORD-08 | Unpaid cancellation does not pretend a refund | cancel branch and pending cancellation | Paid-order denial, cancelled-order denial, durable command tests pass |
| ORD-09 | Protected immutable pending request before send | Existing generic journal, billing purpose and DPAPI | Filesystem/AES-GCM tests pass; two native checks await Windows |
| ORD-10 | Admin/customer WPF entry points usable | OrdersWindow + Administration/Subscription/MainWindow | Source wired; resources/syntax pass; Not Windows-Verified |
| ORD-11 | Existing key/subscription/isolation/queue unchanged | No settings or DesktopClient rewrite | 295 scoped regression checks pass |
| ORD-12 | Install, recover and continue from current state | CMD installer, manifest, PROJECT_STATE | Payload checks completed; user57/58 not yet accepted |

Still open: approved plan/price catalog, real bank reconciliation procedure, payment gateway, refunds/partial payments, invoices, retention, admin MFA, Windows order acceptance, production operations, and actual Meta messaging acceptance. Overall product remains incomplete for commercial launch.
