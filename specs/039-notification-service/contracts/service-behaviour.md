# Contract: Service Behaviour

## Health

`GET /health` answers `200 {"status":"healthy"}` only while the service is receiving, else `503 {"status":"unhealthy"}`. The shape is
unchanged. A kept notification does not change it.

## Log events

One JSON line each, as today.

| Event | Level | Fields | |
|---|---|---|---|
| `notification.logged` | info | `correlationId`, `orderId`, `actionType`, `outcome`, `simulatedEmail` | unchanged |
| `notification.kept` | error | `reason`, `messageId`, `correlationId`, `orderId`, `queue` | new, replaces `notification.parse-failed`. Written after the broker has confirmed the copy. An identifier that cannot be read is `null` |
| `amqp-consumer.started` | info | `exchange`, `queue`, `attempt` | now after the subscription is confirmed |
| `amqp-consumer.lost` | warn | `cause`, `error`, `retryInMs` | new, replaces `connection-error` and `connection-closed`. Once per loss |
| `amqp-consumer.connect-failed` | warn | `step`, `error`, `retryInMs`, `attempt` | `step` is new |

`cause` is one of `consumer-cancelled`, `channel-closed`, `connection-closed`, `acknowledge-failed`, `keep-failed`, with the broker's own
text in `error` if there is one.

`step` is one of `connect`, `open-channel`, `declare-exchange`, `declare-queue`, `bind-queue`, `declare-error-exchange`,
`declare-error-queue`, `bind-error-queue`, `subscribe`.

**Never logged:** the content of an unreadable notification, the parser's error, the connection string, a password.

## An unreadable notification

1. Publish the copy to the `_error` exchange, persistent and mandatory.
2. Wait for the broker's confirmation.
3. Confirmed and not returned: acknowledge the original, log `notification.kept`.
4. Returned, refused, or the channel is gone: do not acknowledge. The attempt ends with the cause `keep-failed`. The next one declares the
   queue again, and the broker delivers the original again.

If the acknowledgement in step 3 is lost with the connection, the message is kept twice. It is never lost.

## Commands

| Command | Does |
|---|---|
| `npm test` | all tests, without broker, container, credentials or network |
| `npm run typecheck` | now also covers `test/` |
