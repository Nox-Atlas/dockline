import assert from "node:assert/strict";

const base = process.env.RELAY ?? "ws://127.0.0.1:8787";
const room = "a".repeat(32);
const token = "b".repeat(64);

function open(role, t = token) {
  const ws = new WebSocket(`${base}/room/${room}?role=${role}`, { headers: { Authorization: `Bearer ${t}` } });
  ws.binaryType = "arraybuffer";
  const queue = [];
  const waiting = [];
  ws.onmessage = (e) => (waiting.length ? waiting.shift()(e.data) : queue.push(e.data));
  ws.next = () => new Promise((ok, ko) => {
    if (queue.length) return ok(queue.shift());
    waiting.push(ok);
    setTimeout(() => ko(new Error(`${role}: timeout`)), 3000);
  });
  ws.opened = new Promise((ok, ko) => { ws.onopen = ok; ws.onerror = () => ko(new Error("refused")); });
  return ws;
}

const phone = open("phone");
await phone.opened;
const pc = open("pc");
await pc.opened;
assert.equal(await phone.next(), "peer-joined");
assert.equal(await pc.next(), "peer-joined");
pc.send(new Uint8Array([1, 2, 3]));
assert.deepEqual([...new Uint8Array(await phone.next())], [1, 2, 3]);
phone.send(new Uint8Array([4]));
assert.deepEqual([...new Uint8Array(await pc.next())], [4]);
await assert.rejects(open("pc", "c".repeat(64)).opened);
const pc2 = open("pc");
await pc2.opened;
assert.equal(await phone.next(), "peer-left");
assert.equal(await phone.next(), "peer-joined");
pc2.close();
assert.equal(await phone.next(), "peer-left");
phone.close();
console.log("relay ok");
process.exit(0);
