import { DurableObject } from "cloudflare:workers";

// One relay for one paired PC and phone. Everything it forwards is already encrypted between the two
// apps, so the relay only ever sees ciphertext. Same protocol as ../RelayRoom.cs.

const OTHER_ROLE = { desktop: "phone", phone: "desktop" };

export default {
  async fetch(request, env) {
    const { pathname } = new URL(request.url);
    if (pathname === "/healthz") return new Response("ok");

    const role = /^\/sefirah\/(desktop|phone)$/.exec(pathname)?.[1];
    if (!role) return new Response(null, { status: 404 });
    if (!(await authorized(request, env))) return new Response(null, { status: 401 });
    if (request.headers.get("Upgrade")?.toLowerCase() !== "websocket") return new Response(null, { status: 400 });

    return env.ROOM.get(env.ROOM.idFromName("sefirah")).fetch(request);
  },
};

async function authorized(request, env) {
  if (!/^[A-Za-z0-9_-]{43}$/.test(env.RELAY_TOKEN ?? "")) return false;
  const digest = (text) => crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  const [presented, expected] = await Promise.all([
    digest(request.headers.get("Authorization") ?? ""),
    digest("Bearer " + env.RELAY_TOKEN),
  ]);
  return crypto.subtle.timingSafeEqual(presented, expected);
}

// Uses the hibernation API, so an idle connection costs nothing. State therefore lives in socket attachments.
export class RelayRoom extends DurableObject {
  async fetch(request) {
    const role = new URL(request.url).pathname.split("/").pop();

    // A device that joins again replaces its earlier connection, which a network change may have left half-open.
    for (const stale of this.ctx.getWebSockets(role)) this.drop(stale);

    const { 0: client, 1: socket } = new WebSocketPair();
    const self = { id: crypto.randomUUID(), role, peer: null };
    this.ctx.acceptWebSocket(socket, [role]);

    const other = this.ctx.getWebSockets(OTHER_ROLE[role]).find((ws) => {
      const state = ws.deserializeAttachment();
      return state && !state.peer && ws.readyState === WebSocket.OPEN;
    });
    if (other) {
      const state = other.deserializeAttachment();
      other.serializeAttachment({ ...state, peer: self.id });
      self.peer = state.id;
    }
    socket.serializeAttachment(self);
    if (other) {
      other.send("ready");
      socket.send("ready");
    }
    return new Response(null, { status: 101, webSocket: client });
  }

  webSocketMessage(socket, message) {
    const target = this.peerOf(socket);
    if (!target || typeof message === "string") return this.drop(socket);
    try {
      target.send(message);
    } catch {
      this.drop(socket);
    }
  }

  webSocketClose(socket) {
    this.drop(socket);
  }

  webSocketError(socket) {
    this.drop(socket);
  }

  peerOf(socket) {
    const state = socket.deserializeAttachment();
    if (!state?.peer) return undefined;
    return this.ctx.getWebSockets(OTHER_ROLE[state.role]).find((ws) => ws.deserializeAttachment()?.id === state.peer);
  }

  drop(socket) {
    const target = this.peerOf(socket);
    for (const ws of [socket, target]) {
      if (!ws) continue;
      ws.serializeAttachment(null);
      try {
        // The apps leave on any text but "ready". A close frame alone doesn't reach a socket that nothing was sent on yet.
        ws.send("closed");
        ws.close(1000);
      } catch {
        // Already closed.
      }
    }
  }
}
