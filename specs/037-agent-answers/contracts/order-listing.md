# Contract: listing orders by status

## `GET /orders?status=<status>` (order-service, internal)

| Request | Answer |
|---|---|
| no `status`, or a blank one | `200` with all orders |
| a valid status, in any case, with or without spaces around it | `200` with the orders in that status |
| a valid status that no order has | `200` with `{"orders":[],"totalCount":0}` |
| anything else, also a number | `400`, naming the seven valid statuses |

```json
{ "orders": [ { "orderId": "ORD-0003", "status": "processing", "totalAmount": 299.99, "refundedAmount": null,
                "expectedDelivery": "2026-12-27" } ], "totalCount": 2 }
```

- The status is the current one, after approved refunds and cancellations.
- Sorted by order ID, at most 50 orders. `totalCount` counts all matches.
- Evaluation fixtures are never listed.

## Tool `list_orders_by_status` (Direct Path, read-only)

`status` is optional.

| Situation | Result |
|---|---|
| orders, or none | `success: true` with the listing |
| `400` | `success: false`: "'<status>' is not a valid order status. Valid values are: pending, processing, shipped, delivered, delayed, cancelled, refunded. Omit the status to list all orders." |
| any other failure | `success: false`: "Order service is temporarily unavailable." |
| the caller went away | the cancellation propagates, as in the other tools |

## Routing (agent instructions, section 3.A)

| The operator asks | Tool |
|---|---|
| which orders are pending, processing, shipped, delivered, cancelled or refunded; or for all orders | `list_orders_by_status` |
| which orders are delayed, missing, have a failed payment, or have a problem | `investigate_order_anomaly` |
| for the status of one named order | `get_order_details` |
| why one named order has a problem | `investigate_order_root_cause` |

The instructions also say:
- if the question names several statuses, call the listing once for each;
- if `totalCount` is higher than the number of listed orders, say that the list is not complete;
- if a question can be read in two ways, use the read-only tool with the smallest scope and say which reading was
  chosen. An unclear question is never a reason to request a refund or a cancellation.
