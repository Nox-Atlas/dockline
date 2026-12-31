import { DurableObject } from "cloudflare:workers";

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    const match = url.pathname.match(/^\/room\/([0-9a-f]{32})$/);
    const role = url.searchParams.get("role");
    const token = request.headers.get("Authorization")?.match(/^Bearer ([0-9a-f]{64})$/)?.[1];
    if (!match) return new Response("Dockline relay", { status: url.pathname === "/" ? 200 : 404 });
    if (request.headers.get("Upgrade") !== "websocket") return new Response("websocket only", { status: 426 });
    if ((role !== "pc" && role !== "phone") || !token) return new Response("forbidden", { status: 403 });
    return env.ROOMS.get(env.ROOMS.idFromName(match[1])).fetch(request);
  },
};

export class Room extends DurableObject {
  async fetch(request) {
    const role = new URL(request.url).searchParams.get("role");
    const token = request.headers.get("Authorization").slice(7);
    const known = await this.ctx.storage.get("token");
    if (known === undefined) await this.ctx.storage.put("token", token);
    else if (known !== token) return new Response("forbidden", { status: 403 });

    const peerRole = role === "pc" ? "phone" : "pc";
    const replaced = this.ctx.getWebSockets(role);
    for (const old of replaced) this.drop(old);
    const [client, server] = Object.values(new WebSocketPair());
    this.ctx.acceptWebSocket(server, [role]);
    const peers = this.ctx.getWebSockets(peerRole);
    if (replaced.length) this.forward(peers, "peer-left");
    if (peers.length) {
      this.forward(peers, "peer-joined");
      this.forward([server], "peer-joined");
    }
    return new Response(null, { status: 101, webSocket: client });
  }

  webSocketMessage(ws, message) {
    if (typeof message === "string" || ws.deserializeAttachment()?.dropped) return;
    // Replaced sockets stay listed until their close completes, which a phone that lost its network never does.
    this.forward(this.ctx.getWebSockets(this.peerOf(ws)), message);
  }

  webSocketClose(ws) {
    if (ws.deserializeAttachment()?.dropped) return;
    this.forward(this.ctx.getWebSockets(this.peerOf(ws)), "peer-left");
    try { ws.close(1000); } catch {}
  }

  webSocketError(ws) {
    this.webSocketClose(ws);
  }

  peerOf(ws) {
    return this.ctx.getTags(ws)[0] === "pc" ? "phone" : "pc";
  }

  drop(ws) {
    ws.serializeAttachment({ dropped: true });
    try { ws.close(4000, "replaced"); } catch {}
  }

  forward(sockets, data) {
    for (const s of sockets) if (!s.deserializeAttachment()?.dropped) try { s.send(data); } catch {}
  }
}
