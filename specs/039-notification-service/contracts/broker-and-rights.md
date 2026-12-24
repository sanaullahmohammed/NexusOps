# Contract: Broker Objects and Rights

## Objects that the service declares, in this order

| Object | Kind | Change |
|---|---|---|
| `notification-requested` | fanout exchange, durable | none |
| `notification-service.notification-requested` | queue, durable, no arguments, bound to it | **none**: other arguments would be refused on an existing queue |
| `notification-service.notification-requested_error` | fanout exchange, durable | new |
| `notification-service.notification-requested_error` | queue, durable, no arguments, bound to it | new |

The `_error` pair is declared before the service subscribes. If it is refused, the service does not receive.

## Rights of `notification-service`

| | Before | After |
|---|---|---|
| configure | the exchange, the queue | + `…_error` |
| write | the queue | + `…_error` |
| read | the exchange, the queue | + `…_error` |

No `_skipped` name. No right for any other participant changes. The right to publish `NotificationRequested` stays with
`workflow-orchestrator` alone.

## Upgrade and rollback

- **Locally** nothing has to be done: the AppHost loads the rights at each start of the broker.
- **In production** the rights come first, then the service. In the wrong order the service stays unhealthy and keeps trying, and it receives as
  soon as the rights are there. Notifications wait in the queue meanwhile.
- **Rollback:** the service first, then the rights. The old service works with either. Kept messages stay in their queue.
