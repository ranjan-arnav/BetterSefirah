"""A simulated phone and the real desktop code, connected through a local relay. Run build_desktop.py first."""
import asyncio, base64, json, os, re, secrets, shutil, sqlite3, ssl, subprocess, sys, time
from datetime import datetime, timedelta, timezone
from pathlib import Path
from cryptography import x509
from cryptography.x509.oid import NameOID
from cryptography.hazmat.primitives import hashes, serialization as S
from cryptography.hazmat.primitives.asymmetric import ec
from websockets.asyncio.client import connect
A = Path(__file__).resolve().parents[2]/"artifacts"; T = A/"tmp"; DOTNET = A/"toolchain/dotnet/dotnet.exe"
DATA = Path(os.environ["LOCALAPPDATA"])/"SefirahE2E"; D = DATA/"Sefirah.E2E/LocalState"
PHONE_NAME, PHONE_MODEL = "Sim Phone", "SIM"
URL, ID, TOKEN, LOG = "ws://127.0.0.1:18787/sefirah", "simphone01", secrets.token_urlsafe(32), T/"calls.log"
APPENV = dict(os.environ, DOTNET_ROOT=str(A/"toolchain/dotnet"), CALL_LOG=str(LOG)); NOWIN = subprocess.CREATE_NO_WINDOW
def start_app(): return subprocess.Popen([DOTNET, T/"deskout/Sefirah.dll"], cwd=T/"deskout", env=APPENV, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
def start_relay(): return subprocess.Popen([DOTNET, A.parent/"relay/bin/Release/net10.0/Sefirah.Relay.dll"], env=dict(os.environ, SEFIRAH_RELAY_TOKEN=TOKEN, ASPNETCORE_URLS="http://127.0.0.1:18787"), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=NOWIN)
key = ec.generate_private_key(ec.SECP256R1()); n = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "SefirahAndroid")]); now = datetime.now(timezone.utc)
cert = x509.CertificateBuilder().subject_name(n).issuer_name(n).public_key(key.public_key()).serial_number(1).not_valid_before(now-timedelta(days=1)).not_valid_after(now+timedelta(days=9)).sign(key, hashes.SHA256())
(T/"phone.pem").write_bytes(key.private_bytes(S.Encoding.PEM, S.PrivateFormat.PKCS8, S.NoEncryption())+cert.public_bytes(S.Encoding.PEM))
PUB = base64.b64encode(cert.public_key().public_bytes(S.Encoding.DER, S.PublicFormat.SubjectPublicKeyInfo)).decode()

class Phone:
    """One relay session. split sends every message in small pieces, the way a slow mobile connection can."""
    async def open(s):
        s.ws = await connect(URL+"/phone", additional_headers={"Authorization": "Bearer "+TOKEN}); assert await asyncio.wait_for(s.ws.recv(), 70) == "ready"
    async def __aenter__(s):
        await s.open()
        x = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); x.load_cert_chain(T/"phone.pem"); s.i, s.o = ssl.MemoryBIO(), ssl.MemoryBIO(); s.t = x.wrap_bio(s.i, s.o, server_side=True); s.got = []; s.buf = b""
        while True:
            try: s.t.do_handshake(); break
            except ssl.SSLWantReadError: await s.flush(); s.i.write(await asyncio.wait_for(s.ws.recv(), 20))
        await s.flush(); s.reader = asyncio.create_task(s.read()); await s.wait("Authentication")
        await s.say({"type": "Authentication", "deviceId": ID, "deviceName": PHONE_NAME, "publicKey": PUB, "model": PHONE_MODEL}); await s.wait("DeviceInfo"); return s
    async def flush(s):
        if s.o.pending: await s.ws.send(s.o.read())
    async def read(s):
        while True:
            try:
                while chunk := s.t.read(65536): s.buf += chunk
                return  # The desktop closed the connection.
            except ssl.SSLWantReadError: pass
            *lines, s.buf = s.buf.split(b"\n"); s.got += [json.loads(l) for l in lines]; s.i.write(await s.ws.recv())
    async def say(s, o, split=0):
        raw = (o if isinstance(o, str) else json.dumps(o, ensure_ascii=False)).encode()+b"\n"
        for k in range(0, len(raw), split or len(raw)): s.t.write(raw[k:k+(split or len(raw))]); await s.flush()
    async def wait(s, kind, timeout=15):
        end = time.time()+timeout
        while time.time() < end:
            for m in s.got:
                if m["type"] == kind: s.got.remove(m); return m
            await asyncio.sleep(.05)
        raise AssertionError(f"desktop did not send {kind}")
    async def __aexit__(s, *a): s.reader.cancel(); await s.ws.close()
class Bluetooth:
    """The phone's Bluetooth service, on a socket. Holds the PC's link until a BluetoothPhone uses it."""
    async def __aenter__(s):
        s.links = asyncio.Queue(); s.server = await asyncio.start_server(s.accept, "127.0.0.1", 18790); return s
    async def accept(s, r, w):
        hello = (await r.readline()).decode().split()
        assert hello[0] == "SEFIRAH1" and hello[2] == ID, hello
        w.write(b"wait\n"); await w.drain(); await s.links.put((r, w))
    async def __aexit__(s, *a):
        s.server.close()
        while not s.links.empty(): s.links.get_nowait()[1].close()
class BluetoothPhone(Phone):
    def __init__(s, bt): s.bt = bt
    async def open(s):
        r, w = await asyncio.wait_for(s.bt.links.get(), 30); w.write(b"ready\n"); await w.drain()
        class Link:
            async def recv(_): d = await r.read(65536); return d if d else await asyncio.sleep(3600)
            async def send(_, d): w.write(d); await w.drain()
            async def close(_): w.close()
        s.ws = Link()
def events(): return LOG.read_text(encoding="utf-8").splitlines() if LOG.exists() else []
async def expect(pattern, since, timeout=8):
    end = time.time()+timeout
    while time.time() < end:
        for e in events()[since:]:
            if re.fullmatch(pattern, e): return e
        await asyncio.sleep(.05)
    raise AssertionError(f"no {pattern!r}; saw {events()[since:]}")
def call(state, number, name=None, can=True):
    c = {"type": "CallInfo", "callState": state, "phoneNumber": number, "canControl": can}
    if name: c["contactInfo"] = {"id": "1", "lookupKey": "k", "displayName": name, "number": number}
    return c
def sql(q):
    c = sqlite3.connect(D/"sefirah.db")
    try: return c.execute(q).fetchall()
    finally: c.close()

async def stress(rounds):
    worst = 0
    for i in range(rounds):
        t = time.time()
        async with Phone() as p:
            took = time.time()-t; worst = max(worst, took)
            if i % 3 == 1: await p.say({"type": "Disconnect"})
            if i % 3 == 2: await p.say(call("Ringing", "1")); await asyncio.sleep(.1)
            if i % 7 == 3: p.ws.transport.abort()
        if took > 10: print(f"  round {i}: {took:.1f}s")
    print(f"PASS {rounds} drops, slowest reconnect {worst:.1f}s")

async def call_history():
    now = int(time.time()*1000); who = {"id": "9", "lookupKey": "q", "displayName": "Dadi", "number": "+911234500000"}
    entry = lambda i, number, **more: {"type": "CallLogInfo", "callLogId": i, "phoneNumber": number, "timestampMillis": now-100000+i*1000, "durationSeconds": 5, "callType": "Outgoing"} | more
    async def history(want):
        s = len(events()); end = time.time()+8
        while True:
            (T/"calls.log.history").write_text(""); e = await expect(r"HISTORY\|.*", s); s = len(events())
            if e == "HISTORY|"+want: return
            assert time.time() < end, e; await asyncio.sleep(.3)
    async with Phone() as p:
        await history(""); await p.say(entry(1, who["number"], contactInfo=who)); await p.say(entry(2, "+911234500001")); await history("+911234500001,Dadi")
        await p.say(entry(3, who["number"])); await history("Dadi,+911234500001,Dadi"); await p.say(entry(3, who["number"], durationSeconds=9)); await history("Dadi,+911234500001,Dadi"); print("PASS the call history updates after each call, also away from Wi-Fi")

async def call_windows():
    await call_history()
    N, click, window = "+919876543210", T/"calls.log.click", T/"calls.log.window"
    async def answer(p, info):
        s = len(events()); click.write_text("Answer"); await p.say(info); show = await expect(r"SHOW\|Ringing\|.*\|buttons", s); return s, show, await p.wait("CallAction")
    async with Phone() as p:
        s, _, a = await answer(p, call("Ringing", N, "Maa")); assert a["actionType"] == "Answer" and not a.get("callId"), a
        await p.say(call("InProgress", N)); w = await expect(r"WINDOW\|.*", s); assert w == "WINDOW|Maa|Audio is on your phone|hold False|mute True", w; print("PASS answering from the PC opens the call window")
        window.write_text("Mute"); a = await p.wait("CallAction"); assert a["actionType"] == "Mute"; await p.say(call("InProgress", N) | {"isMuted": True}); await asyncio.sleep(1)
        window.write_text("Mute"); a = await p.wait("CallAction"); assert a["actionType"] == "Unmute", a; print("PASS Mute and Unmute follow what the phone reports")
        window.write_text("End"); a = await p.wait("CallAction"); assert a["actionType"] == "End"; assert "CLOSED" not in events()[s:]; await p.say(call("Ended", N, can=False)); await expect("CLOSED", s); print("PASS End hangs up, and the window closes when the phone confirms")
        s = len(events()); await p.say(call("Ringing", N)); await expect(r"SHOW.*", s); await p.say(call("InProgress", N)); await expect("REMOVE.*", s); await asyncio.sleep(1.5); assert not any(e.startswith("WINDOW") for e in events()[s:]); await p.say(call("Ended", N, can=False)); print("PASS a call taken on the phone itself opens no window")
        photo = base64.b64encode(bytes.fromhex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c6360f8cfc0f01f0005000201a5f645b40000000049454e44ae426082")).decode()
        wa = {"type": "CallInfo", "callState": "Ringing", "phoneNumber": "", "canControl": True, "callId": "app_x1", "appName": "WhatsApp", "callerName": "Papa 👨", "callerPhoto": photo, "isVideo": True}
        s, show, a = await answer(p, wa); assert show == "SHOW|Ringing|WhatsApp · Incoming video call|Papa 👨|buttons", show; assert a["callId"] == "app_x1" and a["phoneNumber"] == "", a
        await p.say(wa | {"callState": "InProgress"}); w = await expect(r"WINDOW\|.*", s); assert w.startswith("WINDOW|Papa 👨|"), w; print("PASS a WhatsApp video call rings, is answered and opens the window")
        await p.say(wa | {"callState": "Ended"}); await expect("CLOSED", s)
        out = call("InProgress", N, "Maa") | {"isOutgoing": True, "isConnecting": True}
        s = len(events()); await p.say(out); w = await expect(r"WINDOW\|.*", s); assert w == "WINDOW|Maa|Audio is on your phone|hold False|mute False", w; assert any(e.startswith("STATUS|Dialing") for e in events()[s:]), events()[s:]
        await p.say(out | {"isConnecting": False}); await expect(r"STATUS\|Talking\|0:00", s); window.write_text("End"); a = await p.wait("CallAction"); assert (a["actionType"], a["phoneNumber"]) == ("End", N), a; await p.say(call("Ended", N)); await expect("CLOSED", s)
        assert sum(e.startswith("WINDOW") for e in events()[s:]) == 1; print("PASS a call made from the phone opens the window, dials, connects and can be hung up")
        s = len(events()); await p.say(call("InProgress", "") | {"isOutgoing": True, "callerName": "Maa"}); await expect(r"WINDOW\|Maa\|.*", s); await p.say(call("Ended", "")); await expect("CLOSED", s); print("PASS so does one without a number, with the name from the phone app")
        s = len(events()); wo = wa | {"callId": "app_x2", "callState": "InProgress", "isVideo": False, "isOutgoing": True, "isConnecting": True}
        await p.say(wo); await p.say(wo | {"isConnecting": False}); await expect(r"WINDOW\|Papa 👨\|.*", s); await expect(r"STATUS\|Talking\|0:0\d", s); await p.say(wo | {"callState": "Ended"}); await expect("CLOSED", s); print("PASS and a WhatsApp call made from the phone")
        dial = T/"calls.log.dial"; s = len(events()); dial.write_text(N); a = await p.wait("CallAction"); assert (a["actionType"], a["phoneNumber"]) == ("Dial", N), a; assert "DIALER|True|False" in events()[s:], events()[s:]
        await p.say({"type": "DialResult", "status": "Started"}); await p.say(out); await expect(r"WINDOW\|Maa\|.*", s); await p.say(call("Ended", N)); await expect("CLOSED", s); assert not [m for m in p.got if m["type"] == "CallAction"]; print("PASS dialing on the PC makes the phone call, once however often it is clicked")
        await asyncio.sleep(3); s = len(events()); dial.write_text(N); await p.wait("CallAction"); await p.say({"type": "DialResult", "status": "NotAllowed"}); await expect(r"SHOW\|MissedCall\|The call wasn't made\|On your phone, .*Call notifier\.\|", s)
        s = len(events()); dial.write_text(N); await p.wait("CallAction"); await expect(r"SHOW\|MissedCall\|The call wasn't made\|Your phone didn't answer\. .*\|", s, 12); print("PASS a call the phone can't make says why")
        s, _, _ = await answer(p, wa); await p.say(wa | {"callState": "InProgress"}); await expect(r"WINDOW\|.*", s)
    await asyncio.sleep(2)
    async with Phone() as p:
        await p.say(wa | {"callState": "InProgress"}); await asyncio.sleep(10); assert "CLOSED" not in events()[s:]; print("PASS the window survives a change of route")
    async with Phone() as p:
        await expect("CLOSED", s, 14); print("PASS and closes when the phone comes back without the call")

async def photos():
    import io
    from PIL import Image
    def jpeg(size, n): b = io.BytesIO(); Image.effect_noise(size, 20+n).convert("RGB").save(b, "JPEG", quality=85); return b.getvalue()
    original = os.urandom(3_000_000); saved = Path(str(LOG)+".saved"); shutil.rmtree(saved, ignore_errors=True)
    info = [{"id": 100+i, "name": f"IMG_{i}.jpg", "mimeType": "image/jpeg", "added": int(time.time())-i*3600, "modified": 1700000000+i, "size": 3_000_000} for i in range(20)]
    info[2]["name"] = "..\\\\..\\\\evil:name.jpg"; thumbs = {p["id"]: jpeg((320, 240), i) for i, p in enumerate(info)}; preview = jpeg((2048, 1536), 5); asked = []; lose = {("Thumbnail", 105, 0), ("Original", 101, 96*1024)}
    async def serve(p, photos, status="Available", stop_after=None):
        parts = 0
        while True:
            for m in list(p.got):
                if m["type"] == "PhotoListRequest": p.got.remove(m); asked.append("list"); await p.say({"type": "PhotoList", "photos": photos, "status": status})
                if m["type"] == "PhotoRequest":
                    p.got.remove(m); key = (m.get("version", "Thumbnail"), m["id"], m.get("offset", 0)); asked.append(key)
                    if key in lose: lose.remove(key); continue
                    if key[0] == "Original": parts += 1
                    if stop_after and parts > stop_after: return
                    whole = b"" if m["id"] == 119 else {"Thumbnail": thumbs[m["id"]], "Preview": preview, "Original": original}[key[0]]
                    await p.say({"type": "PhotoData", "id": m["id"], "version": key[0], "offset": key[2], "total": len(whole), "data": base64.b64encode(whole[key[2]:key[2]+m["length"]]).decode()})
            await asyncio.sleep(.02)
    async def do(command, timeout=25, **want):
        end = time.time()+timeout; first = True; names = ("count", "thumbs", "message", "name", "image", "status", "save")
        while True:
            s = len(events()); Path(str(LOG)+".photos").write_text(command if first else "state"); first = False
            e = dict(zip(names, (await expect(r"PHOTOS\|.*", s)).split("|")[1:]))
            if all(re.fullmatch(v, e[k]) for k, v in want.items()): return e
            assert time.time() < end, (want, e); await asyncio.sleep(.4)
    async with Phone() as p:
        task = asyncio.create_task(serve(p, info)); t = time.time()
        await do("page", count="20", thumbs="19"); print(f"PASS 20 photos, with thumbnails for all that can be read, and one lost piece asked for again ({time.time()-t:.0f}s)")
        e = await do("open 0", image="True", name="IMG_0.jpg"); assert e["save"] == "Save original (2.9 MB)", e; n = len(asked); await do("open 1", image="True"); await do("open 0", image="True")
        assert not [a for a in asked[n:] if a[1] == 100]; print("PASS a photo opens, and opening it again sends nothing")
        await do("save", status="Saved as IMG_0.jpg"); assert (saved/"IMG_0.jpg").read_bytes() == original; await do("save", status=r"Saved as IMG_0 \(1\).jpg"); print("PASS the original is saved intact, and never over an existing file")
        await do("open 2", image="True"); e = await do("save", status="Saved as .*"); assert sorted(f.name for f in saved.iterdir()) == ["IMG_0 (1).jpg", "IMG_0.jpg", "evil_name.jpg"], list(saved.iterdir()); print("PASS a file name can't lead outside the folder")
        await do("open 19", status="The photo couldn't be loaded. Try again."); print("PASS a deleted photo says so")
        n = len(asked); new = [{**info[0], "id": 200, "name": "new.jpg"}] + info[:19]; thumbs[200] = thumbs[100]; task.cancel(); task = asyncio.create_task(serve(p, new)); await p.say({"type": "PhotosChanged"})
        await asyncio.sleep(2); await do("open 0", name="new.jpg", image="True"); assert [a for a in asked[n:] if a != "list" and a[0] == "Thumbnail"] == [("Thumbnail", 200, 0)], asked[n:]; print("PASS a new photo appears by itself, and only its thumbnail is sent")
        await do("open 2", image="True", name="IMG_1.jpg"); task.cancel(); task = asyncio.create_task(serve(p, new, stop_after=12)); await do("save"); await asyncio.wait_for(task, 20)
    async with Phone() as p:
        task = asyncio.create_task(serve(p, new)); t = time.time()
        await do("state", status="Saved as IMG_1.jpg", timeout=40); assert (saved/"IMG_1.jpg").read_bytes() == original; print(f"PASS a download continues after the connection changes ({time.time()-t:.0f}s)")
        s = len(events()); click = T/"calls.log.click"; click.write_text("Answer"); await do("open 5", name="IMG_4.jpg"); await do("save"); t = time.time(); await p.say(call("Ringing", "+911")); await p.wait("CallAction", 5); print(f"PASS a call gets through during a download ({time.time()-t:.1f}s)"); await p.say(call("MissedCall", "+911"))
        task.cancel(); await do("leave"); task = asyncio.create_task(serve(p, [], "Off")); await p.say({"type": "PhotosChanged"}); await asyncio.sleep(.5); n = len(asked); await asyncio.sleep(1); assert "list" not in asked[n:]
        await do("page", count="0", message="Recent photos are turned off.*"); print("PASS nothing is asked for while the page is closed, and it says when photos are off"); task.cancel()
    shutil.rmtree(saved, ignore_errors=True)

class SlowBluetooth(Bluetooth):
    """Takes in what a real radio does next to Wi-Fi, with little buffered on the way."""
    RATE = 80 * 1024
    async def __aenter__(s):
        import socket
        s.links = asyncio.Queue(); l = socket.socket(); l.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 8192); l.bind(("127.0.0.1", 18790))
        s.server = await asyncio.start_server(s.accept, sock=l, limit=4096); return s
class SlowPhone(BluetoothPhone):
    async def open(s):
        await super().open(); fast = s.ws.recv; s.bytes = 0
        async def recv(): d = await fast(); s.bytes += len(d); await asyncio.sleep(len(d)/SlowBluetooth.RATE); return d
        s.ws.recv = recv
async def images():
    copy = lambda kb: Path(str(LOG)+".image").write_bytes(os.urandom(kb*1024)); img = lambda m: len(base64.b64decode(m["content"]))//1024
    async with SlowBluetooth() as bt:
        async with SlowPhone(bt) as p:
            await asyncio.sleep(1); p.got.clear(); t = time.time(); start = p.bytes; copy(140); m = await p.wait("ClipboardInfo", 30); took = time.time()-t; assert img(m) == 140
            print(f"PASS a 140 KB screenshot takes {took:.1f}s at 80 KB/s, the link is {(p.bytes-start)/1024/took/80:.0%} used"); await p.say({"type": "ClipboardReceived"})
            t = time.time(); copy(140); await asyncio.sleep(1.2); s = len(events()); t = time.time(); await p.say(call("Ringing", "+911", "Maa")); await expect(r"SHOW.*", s); print(f"PASS the other direction stays free meanwhile ({time.time()-t:.1f}s)"); await p.say(call("InProgress", "+911")); await p.wait("ClipboardInfo", 30); await p.say({"type": "ClipboardReceived"})
            p.got.clear(); copy(220); await asyncio.sleep(2)
        # Out of range with the image half sent.
        t = time.time()
        async with Phone() as p: m = await p.wait("ClipboardInfo", 10); assert img(m) == 220; print(f"PASS an image that was cut off is sent again over the relay ({time.time()-t:.1f}s)"); await p.say({"type": "ClipboardReceived"}); await asyncio.sleep(.5)
        async with Phone() as p: 
            await asyncio.sleep(3); assert not [m for m in p.got if m["type"] == "ClipboardInfo"]; print("PASS a confirmed image is not sent again")
            data = os.urandom(50*1024); f = Path(str(LOG)+".image"); f.write_bytes(data); await p.wait("ClipboardInfo"); f.write_bytes(data); await asyncio.sleep(2.5); assert not [m for m in p.got if m["type"] == "ClipboardInfo"]; print("PASS the same screenshot announced twice is sent once")

async def main():
    if len(sys.argv) > 1 and sys.argv[1] == "images": return await images()
    if len(sys.argv) > 1 and sys.argv[1] == "photos": return await photos()
    if len(sys.argv) > 1 and sys.argv[1] == "calls": return await call_windows()
    if len(sys.argv) > 1: return await stress(int(sys.argv[1]))
    N = "+919876543210"
    async with Phone() as p:
        a = await p.wait("ActionList"); assert isinstance(a["actions"], list); print("PASS the PC's power buttons arrive over the relay")
        s = len(events()); (T/"calls.log.click").write_text("Answer"); await p.say(call("Ringing", N, "Maa 📞"))
        await expect(r"SHOW\|Ringing\|.*\|Maa 📞\|buttons", s); a = await p.wait("CallAction"); assert (a["actionType"], a["phoneNumber"]) == ("Answer", N), a
        await p.say(call("InProgress", N)); await expect(rf"REMOVE\|call_{ID}_\{N}", s); print("PASS Answer reaches the phone and the alert goes away")
        s = len(events()); (T/"calls.log.click").write_text("Decline"); await p.say(call("Ringing", N)); a = await p.wait("CallAction"); assert a["actionType"] == "Decline"
        await p.say(call("MissedCall", N)); await expect(r"REMOVE\|.*", s); await asyncio.sleep(1); assert not any("MissedCall" in e for e in events()[s:]); print("PASS Decline reaches the phone and is not reported as missed")
        s = len(events()); await p.say(call("Ringing", N)); await expect(r"SHOW\|Ringing\|.*", s); await p.say(call("MissedCall", N)); await expect(r"SHOW\|MissedCall\|.*\|Maa 📞\|", s); print("PASS an unanswered call becomes a missed call")
        s = len(events()); (T/"calls.log.click").write_text("Answer"); await p.say(call("Ringing", "")); await expect(r"SHOW\|Ringing\|.*\|\D+\|buttons", s); a = await p.wait("CallAction"); assert a["phoneNumber"] == ""; await p.say(call("InProgress", "")); print("PASS a withheld number can be answered")
        s = len(events()); await p.say(call("Ringing", "+911111111111", can=False)); await expect(r"SHOW\|Ringing\|.*\|", s); await p.say(call("InProgress", "+911111111111")); print("PASS no buttons without the phone's permission")
        s = len(events()); await p.say(call("Ringing", N)); await p.say(call("InProgress", N)); await asyncio.sleep(2); assert events()[s:][-1].startswith("REMOVE"), events()[s:]; print("PASS answering at once on the phone leaves no alert behind")
        body = "नमस्ते 📱 "*500; await p.say('{"type":"SomethingNew","x":1}'); await p.say({"type": "NotificationInfo", "notificationKey": "k1", "infoType": "New", "timestampMillis": int(time.time()*1000), "appPackage": "com.example", "appName": "Example", "title": "संदेश", "text": body}, split=7)
        for _ in range(100):
            if r := sql("select Text from NotificationEntity where NotificationKey='k1'"): break
            await asyncio.sleep(.1)
        assert r and r[0][0] == body; print("PASS text split mid-character arrives intact, unknown messages are skipped")
        s = len(events()); (T/"calls.log.click").write_text("Answer"); await p.say(call("Ringing", N)); await expect(r"SHOW\|Ringing\|.*", s)
    await expect(r"SHOW\|MissedCall\|.*\|.*\|", s); print("PASS Answer after the phone dropped off says so")
    t = time.time()
    async with Phone() as p: await p.say({"type": "Disconnect"}); await asyncio.sleep(.5)
    async with Phone() as p:
        s = len(events()); await p.say(call("Ringing", N)); await expect(r"SHOW\|Ringing\|.*\|buttons", s); await p.say(call("InProgress", N)); print(f"PASS calls still arrive after the phone restarts and reconnects ({time.time()-t:.0f}s)")
    (T/"calls.log.click").unlink(missing_ok=True)
    async def usable(p, t, label):
        s = len(events()); await p.say(call("Ringing", N)); await expect(r"SHOW\|Ringing\|.*", s); await p.say(call("InProgress", N)); print(f"PASS {label} ({time.time()-t:.1f}s)")

    # Away from home the local attempt can only time out, which takes 10 seconds.
    await asyncio.sleep(4); (T/"calls.log.refresh").write_text(""); await asyncio.sleep(4); t = time.time()
    async with Phone() as p: await usable(p, t, "the relay connects while the PC is still looking on Wi-Fi"); assert time.time()-t < 5, "too slow"

    # On Wi-Fi, then gone without closing the connection, which the PC can't see.
    await asyncio.sleep(5); ports = {int(x) for x in re.findall(r":(52[56]\d)\s+\S+\s+LISTENING\s+%d\b" % procs[-1].pid, subprocess.run(["netstat", "-ano"], capture_output=True, text=True).stdout)}
    port = ports.pop()
    async def lan():
        x = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT); x.check_hostname = False; x.verify_mode = ssl.CERT_NONE; x.load_cert_chain(T/"phone.pem")
        r, w = await asyncio.open_connection("127.0.0.1", port, ssl=x, limit=2**24)
        w.write((json.dumps({"type": "Authentication", "deviceId": ID, "deviceName": PHONE_NAME, "publicKey": PUB, "model": PHONE_MODEL})+"\n").encode()); await w.drain()
        while b'"DeviceInfo"' not in await asyncio.wait_for(r.readline(), 10): pass
        return r, w
    r, w = await lan()
    await asyncio.sleep(18); t = time.time()
    async with Phone() as p:
        await usable(p, t, "switches to the relay although Wi-Fi still looks connected"); assert time.time()-t < 5, "too slow"
        await asyncio.sleep(3); await usable(p, time.time(), "and stays there")
    w.close()

    async with Bluetooth() as bt:
        async with BluetoothPhone(bt) as p:
            await usable(p, time.time(), "works over Bluetooth"); assert (await p.wait("ConnectionPriority"))["preferRelay"] is False
            t = time.time()
            async with Phone() as r:
                assert "preferRelay" in await r.wait("ConnectionPriority"); await usable(r, t, "the relay takes over from Bluetooth when the phone prefers it")
        async with Phone() as p:
            await usable(p, time.time(), "Bluetooth lost: the relay takes over"); t = time.time()
            async with BluetoothPhone(bt) as b:
                await usable(b, t, "nearby again: Bluetooth takes over from the relay")
                await asyncio.sleep(4); await usable(b, time.time(), "and stays there")
        await asyncio.sleep(3); r, w = await lan()
        await asyncio.sleep(5); assert bt.links.qsize() == 1, bt.links.qsize(); print("PASS the PC keeps one Bluetooth link waiting while on Wi-Fi"); t = time.time()
        async with BluetoothPhone(bt) as p: await usable(p, t, "Wi-Fi lost: Bluetooth takes over at once"); assert time.time()-t < 5, "too slow"
        w.close()

def session(entry, settings=None):
    """Starts a fresh desktop app paired with the simulated phone, runs entry, and removes the app's data again."""
    assert not DATA.exists(), f"{DATA} already exists and may hold real app data"
    global procs
    procs = [start_app()]
    try:
        for _ in range(80):
            if (D/"Sefirah.pfx").exists() and (D/"sefirah.db").exists(): break
            time.sleep(.5)
        time.sleep(4); procs[0].kill(); procs[0].wait()
        LOG.unlink(missing_ok=True)
        c = sqlite3.connect(D/"sefirah.db"); c.execute("insert into PairedDeviceEntity(DeviceId,Name,Model,Certificate,Addresses) values(?,?,?,?,?)", (ID, PHONE_NAME, PHONE_MODEL, cert.public_bytes(S.Encoding.DER), json.dumps([{"Address": "10.255.255.1", "IsEnabled": True}]))); c.commit(); c.close()
        (D/"Devices"/ID).mkdir(parents=True, exist_ok=True)
        (D/"Devices"/ID/"settings.json").write_text(json.dumps({"MobileRelayCode": f"{URL}#{TOKEN}", "ClipboardSend": False, "ClipboardReceive": False, "ShowNotificationToast": False, "AdbAutoConnect": False} | (settings or {})))
        procs += [start_relay()]; time.sleep(2); procs += [start_app()]; asyncio.run(entry())
    finally:
        for p in procs:
            if p.poll() is None: p.kill(); p.wait()
        time.sleep(1); (T/"app.log").write_bytes(b"".join(f.read_bytes() for f in (D/"Logs").glob("*.log"))); shutil.rmtree(DATA, ignore_errors=True)

if __name__ == "__main__":
    session(main)
