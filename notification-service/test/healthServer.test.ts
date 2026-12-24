import assert from "node:assert/strict";
import { once } from "node:events";
import type { AddressInfo } from "node:net";
import test from "node:test";
import { startHealthServer } from "../src/healthServer.ts";

test("health follows the subscription, and only /health exists", async (t) => {
  t.mock.method(console, "log", () => {});
  let receiving = false;
  const server = startHealthServer(0, () => receiving);
  t.after(() => server.close());
  await once(server, "listening");
  const base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
  const health = async () => { const r = await fetch(`${base}/health`); return [r.status, r.headers.get("content-type"), await r.json()]; };

  assert.deepEqual(await health(), [503, "application/json; charset=utf-8", { status: "unhealthy" }]);
  receiving = true;
  assert.deepEqual(await health(), [200, "application/json; charset=utf-8", { status: "healthy" }]);
  receiving = false;
  assert.equal((await health())[0], 503);

  assert.equal((await fetch(`${base}/other`)).status, 404);
  assert.equal((await fetch(`${base}/health`, { method: "POST" })).status, 404);
});
