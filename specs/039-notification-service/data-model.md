# Data Model: Notification Service

Nothing is stored in a database. There is no migration and no change to a message type.

## 1. Notification (unchanged)

MassTransit's envelope, of which the service reads only `message`:

| Value | Rule |
|---|---|
| `correlationId`, `orderId`, `actionType`, `outcome`, `message` | a text that is not blank |
| anything else | ignored |

## 2. Result of reading

| Result | Holds |
|---|---|
| readable | the five values |
| unreadable | `reason`, and `reference` and `orderId` if they pass the check of research D5 |

Reasons: `not valid UTF-8`, `not valid JSON`, `no message object`, `missing or not a text: <names>`.

## 3. Kept notification

A message in the queue `notification-service.notification-requested_error`:

- body: unchanged;
- properties: as received, without `expiration` and `user_id`, and always persistent;
- one header more: `nexusops-reason`.

It has no time or length limit. It ends when a person returns or removes it.

## 4. State of the consumer

| State | `/health` | Leaves it when |
|---|---|---|
| connecting | `503` | the subscription is confirmed → receiving; a step fails or 30 s pass → closing |
| receiving | `200` | a `null` delivery, `error` or `close` of channel or connection, a returned copy, a failed `ack` → closing |
| closing | `503` | the old connection has ended → waiting |
| waiting | `503` | the delay has passed → connecting |

Delays: 1, 2, 5, 10, 30, 30, … seconds. The row starts again if the service had been receiving for at least 30 s.

## 5. Seed order ORD-0011

| | Before | After |
|---|---|---|
| line | 2 × "Wireless Charging Pad" at 64.99 | 2 × "Noise Cancelling Earbuds" at 179.99 |
| total | 129.98 | 359.98 |
