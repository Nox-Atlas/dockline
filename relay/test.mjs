import assert from "node:assert/strict";
import crypto from "node:crypto";
import net from "node:net";
import tls from "node:tls";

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
// A phone that lost its network leaves a socket that never answers, not even the close.
function mute() {
  const url = new URL(base);
  const secure = url.protocol === "wss:";
  return new Promise((ok, ko) => {
    const socket = (secure ? tls : net).connect({ host: url.hostname, port: url.port || (secure ? 443 : 80), servername: secure ? url.hostname : undefined }, () => {
      socket.write(`GET /room/${room}?role=phone HTTP/1.1\r\nHost: ${url.host}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n` +
        `Sec-WebSocket-Version: 13\r\nSec-WebSocket-Key: ${crypto.randomBytes(16).toString("base64")}\r\nAuthorization: Bearer ${token}\r\n\r\n`);
    });
    socket.once("data", (d) => (d.toString().includes(" 101 ") ? ok(socket) : ko(new Error("mute phone refused"))));
    socket.on("error", ko);
  });
}

const dead = await mute();
const back = open("phone");
await back.opened;
const pc3 = open("pc");
await pc3.opened;
assert.equal(await back.next(), "peer-joined");
pc3.send(new Uint8Array([5]));
assert.deepEqual([...new Uint8Array(await back.next())], [5]);
dead.destroy();
console.log("relay ok");
process.exit(0);
