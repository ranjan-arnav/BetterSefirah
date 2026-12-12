"""Makes the README screenshots: the desktop test copy, a simulated phone with made-up people, and pictures drawn here.
Nothing in them comes from a real phone. Run build_desktop.py first, then this. The images go to .github/readme-images."""
import asyncio, base64, io, math, os, random, sys, time
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont

sys.path.insert(0, str(Path(__file__).parent))
import run as R

R.PHONE_NAME, R.PHONE_MODEL = "OnePlus 12", "CPH2581"
R.APPENV["SEFIRAH_DEMO"] = "1"
OUT = Path(__file__).resolve().parents[2]/".github/readme-images"
FONT = "C:/Windows/Fonts/segoeuib.ttf"
NOW = int(time.time()*1000)
MIN = 60_000

def b64(image, quality=88):
    data = io.BytesIO(); image.convert("RGB").save(data, "JPEG", quality=quality); return base64.b64encode(data.getvalue()).decode()

def png64(image):
    data = io.BytesIO(); image.save(data, "PNG"); return base64.b64encode(data.getvalue()).decode()

def gradient(size, top, bottom):
    w, h = size; image = Image.new("RGB", size); draw = ImageDraw.Draw(image)
    for y in range(h):
        t = y/max(1, h-1); draw.line([(0, y), (w, y)], fill=tuple(int(a+(b-a)*t) for a, b in zip(top, bottom)))
    return image

def landscape(size, seed, sky=((36, 52, 120), (250, 160, 110)), sun=(255, 214, 150), hills=((60, 40, 90), (35, 25, 60), (20, 14, 36)), water=False):
    rng = random.Random(seed); w, h = size; image = gradient(size, *sky); draw = ImageDraw.Draw(image, "RGBA")
    sx, sy, r = w*rng.uniform(.25, .75), h*rng.uniform(.3, .5), min(w, h)*rng.uniform(.07, .12)
    for k in range(6, 0, -1): draw.ellipse([sx-r*k/2.2, sy-r*k/2.2, sx+r*k/2.2, sy+r*k/2.2], fill=sun+(18,))
    draw.ellipse([sx-r, sy-r, sx+r, sy+r], fill=sun)
    for i, color in enumerate(hills):
        base = h*(.55+i*.13); points = [(0, h)]
        phase, amp = rng.uniform(0, 6), h*rng.uniform(.04, .09)
        for x in range(0, w+20, 20):
            points.append((x, base - amp*math.sin(x/w*rng.uniform(2, 5)+phase) - amp*.4*math.sin(x/w*13+phase*2)))
        points.append((w, h)); draw.polygon(points, fill=color)
    if water:
        draw.rectangle([0, h*.78, w, h], fill=sky[0]+(170,))
        for y in range(int(h*.79), h, max(2, h//90)): draw.line([(sx-r*1.2, y), (sx+r*1.2, y)], fill=sun+(60,), width=1)
    return image.filter(ImageFilter.GaussianBlur(.6))

PALETTES = [
    dict(sky=((36, 52, 120), (250, 160, 110)), sun=(255, 214, 150), hills=((60, 40, 90), (35, 25, 60), (20, 14, 36))),
    dict(sky=((120, 190, 235), (225, 240, 250)), sun=(255, 250, 225), hills=((90, 150, 110), (55, 110, 80), (30, 70, 50))),
    dict(sky=((15, 20, 45), (80, 60, 140)), sun=(240, 240, 255), hills=((40, 40, 80), (25, 25, 55), (10, 10, 30))),
    dict(sky=((250, 120, 90), (255, 210, 140)), sun=(255, 245, 210), hills=((170, 80, 70), (120, 50, 60), (70, 30, 45)), water=True),
    dict(sky=((70, 140, 200), (190, 225, 245)), sun=(255, 255, 240), hills=((200, 190, 160), (150, 140, 110), (90, 120, 90)), water=True),
    dict(sky=((40, 90, 80), (190, 220, 170)), sun=(250, 250, 200), hills=((60, 110, 70), (40, 80, 55), (25, 50, 35))),
]

def photo(i, size):
    return landscape(size, 100+i, **PALETTES[i % len(PALETTES)])

def avatar(seed, colors):
    image = gradient((256, 256), *colors); draw = ImageDraw.Draw(image, "RGBA")
    skin = random.Random(seed).choice([(240, 200, 170), (210, 160, 120), (170, 120, 90), (120, 85, 60)])
    draw.ellipse([78, 40, 178, 150], fill=skin)
    draw.ellipse([38, 150, 218, 330], fill=(255, 255, 255, 90))
    return image

def app_icon(letter, color):
    image = Image.new("RGBA", (192, 192), (0, 0, 0, 0)); draw = ImageDraw.Draw(image)
    draw.rounded_rectangle([0, 0, 191, 191], radius=44, fill=color)
    font = ImageFont.truetype(FONT, 104); box = draw.textbbox((0, 0), letter, font=font)
    draw.text(((192-box[2]-box[0])/2, (192-box[3]-box[1])/2), letter, font=font, fill="white")
    return image

def album_art():
    image = gradient((512, 512), (255, 90, 120), (70, 40, 160)); draw = ImageDraw.Draw(image, "RGBA")
    for k in range(9): draw.ellipse([256-28*k, 300-28*k, 256+28*k, 300+28*k], outline=(255, 255, 255, 60), width=3)
    draw.rectangle([0, 360, 512, 512], fill=(20, 10, 40, 150)); return image

PEOPLE = {
    "Mom": ("+919000000101", avatar(1, ((255, 170, 120), (230, 90, 110)))),
    "Priya Sharma": ("+919000000102", avatar(2, ((140, 200, 255), (90, 110, 230)))),
    "Rahul Verma": ("+919000000103", None),
    "Ananya": ("+919000000104", avatar(4, ((150, 230, 190), (60, 160, 140)))),
    "Kabir Mehta": ("+919000000105", None),
    "Dad": ("+919000000106", avatar(6, ((250, 220, 130), (230, 150, 60)))),
}

def contact(name, i):
    number, picture = PEOPLE[name]
    return {"type": "ContactInfo", "id": str(i), "lookupKey": f"demo{i}", "displayName": name, "number": number} | ({"photoBase64": b64(picture)} if picture else {})

def notification(key, app, package, letter, color, minutes, title, text=None, messages=(), large=None, reply=False, actions=()):
    return {"type": "NotificationInfo", "notificationKey": key, "infoType": "Active", "timestampMillis": NOW-minutes*MIN, "appPackage": package, "appName": app,
            "title": title, "text": text, "messages": [{"sender": s, "text": t} for s, t in messages], "appIcon": png64(app_icon(letter, color)),
            "largeIcon": b64(large) if large else None, "replyResultKey": "reply" if reply else None,
            "actions": [{"notificationKey": key, "label": a, "actionIndex": n} for n, a in enumerate(actions)]}

NOTIFICATIONS = [
    notification("n1", "WhatsApp", "com.whatsapp", "W", (37, 211, 102), 2, "Priya Sharma", "Grab a table by the window?", [("Priya Sharma", "Reached the café ☕"), ("Priya Sharma", "Grab a table by the window?")], PEOPLE["Priya Sharma"][1], True, ["Mark as read"]),
    notification("n2", "Calendar", "com.google.android.calendar", "31", (66, 133, 244), 9, "Team standup", "In 15 minutes · Video call"),
    notification("n3", "Gmail", "com.google.android.gm", "M", (219, 68, 55), 26, "Your order has shipped", "It arrives tomorrow between 10 AM and 2 PM.", actions=["Archive", "Reply"]),
    notification("n4", "Telegram", "org.telegram.messenger", "T", (42, 171, 238), 48, "Study group", None, [("Kabir", "Notes for tomorrow are in the drive"), ("Ananya", "Thanks! Will go through them tonight")], reply=True),
    notification("n5", "Spotify", "com.spotify.music", "S", (30, 215, 96), 75, "Your Daily Mix is ready", "Fresh picks based on what you played this week."),
]

CALLS = [
    ("Priya Sharma", 6, 312, "Outgoing"), ("Mom", 54, 845, "Incoming"), ("+919000000777", 98, 0, "Missed"), ("Rahul Verma", 160, 128, "Outgoing"),
    ("Ananya", 300, 0, "Missed"), ("Dad", 520, 1460, "Incoming"), ("Kabir Mehta", 1500, 64, "Outgoing"), ("Mom", 2900, 410, "Outgoing"),
]

def number_of(who): return PEOPLE[who][0] if who in PEOPLE else who

THREADS = {
    1: ("Rahul Verma", [(1, 240, "Are you coming for the match at 6?"), (2, 236, "Yes! Leaving office at 5:15"), (1, 230, "Perfect. I'll book the turf"),
                        (2, 90, "Running 10 mins late, traffic 😅"), (1, 85, "No worries, we'll warm up"), (2, 20, "Reached!"), (1, 19, "Court 3 👍")]),
    2: ("Mom", [(1, 400, "Did you eat?"), (2, 395, "Yes, had lunch at the canteen"), (1, 60, "Call me when you're free")]),
    3: ("Priya Sharma", [(2, 30, "On my way"), (1, 3, "Grab a table by the window?")]),
    4: ("AD-BANKMS", [(1, 700, "Rs 2,500.00 credited to A/c XX1234 on 12-Dec. Avl bal Rs 18,240.50")]),
    5: ("Kabir Mehta", [(1, 1600, "Thanks for the notes!"), (2, 1590, "Anytime")]),
}

def text_message(thread, index, kind, minutes, body):
    who = THREADS[thread][0]
    return {"uniqueId": thread*100+index, "addresses": [number_of(who)], "body": body, "timestamp": NOW-minutes*MIN, "messageType": kind, "read": True, "subscriptionId": 1}

def messages_of(thread): return [text_message(thread, n, *m) for n, m in enumerate(THREADS[thread][1])]

PHOTOS = [{"id": 500+i, "name": f"IMG_20261212_{180000-i*1111:06d}.jpg", "mimeType": "image/jpeg", "added": int(time.time())-i*5400, "modified": int(time.time())-i*5400, "size": 3_100_000+i*41_000} for i in range(20)]
THUMBS = {p["id"]: b64(photo(i, (480, 360)), 85) for i, p in enumerate(PHOTOS)}
PREVIEW = b64(photo(0, (2400, 1800)), 90)

async def serve(phone):
    """Answers what the desktop asks for, like the phone app does."""
    while True:
        for m in list(phone.got):
            kind = m["type"]
            if kind == "ConversationsRequest":
                phone.got.remove(m)
                for thread in THREADS:
                    last = messages_of(thread)[-1]
                    await phone.say({"type": "ConversationInfo", "threadId": thread, "recipients": last["addresses"], "checksum": thread, "message": last})
            elif kind == "MessagesRequest":
                phone.got.remove(m); wanted = m.get("messageIds")
                messages = [x for x in messages_of(m["threadId"]) if not wanted or x["uniqueId"] in wanted]
                await phone.say({"type": "MessageList", "threadId": m["threadId"], "kind": "History" if wanted else "Open", "messages": messages, "checksum": m["threadId"]})
            elif kind == "PhotoListRequest":
                phone.got.remove(m); await phone.say({"type": "PhotoList", "photos": PHOTOS, "status": "Available"})
            elif kind == "PhotoRequest":
                phone.got.remove(m); whole = base64.b64decode(PREVIEW if m.get("version") == "Preview" else THUMBS.get(m["id"], THUMBS[500]))
                part = whole[m.get("offset", 0):m.get("offset", 0)+m["length"]]
                await phone.say({"type": "PhotoData", "id": m["id"], "version": m.get("version", "Thumbnail"), "offset": m.get("offset", 0), "total": len(whole), "data": base64.b64encode(part).decode()})
        await asyncio.sleep(.05)

async def shot(command, timeout=30):
    s = len(R.events()); (R.T/"calls.log.shot").write_text(command); e = await R.expect(r"SHOT\|.*", s, timeout)
    assert "error" not in e, e; return e

async def photos(command):
    s = len(R.events()); Path(str(R.LOG)+".photos").write_text(command); await R.expect(r"PHOTOS\|.*", s)

async def save(name, target="main"):
    e = await shot(f"save|{OUT/name}|{target}"); print(name, e.split("|")[2:4])
    # Windows draws a window's backdrop, which isn't part of what the app renders.
    image = Image.open(OUT/name).convert("RGBA"); backdrop = Image.new("RGBA", image.size, (32, 32, 32, 255))
    Image.alpha_composite(backdrop, image).convert("RGB").save(OUT/name, optimize=True)

async def entry():
    async with R.Phone() as phone:
        server = asyncio.create_task(serve(phone))
        await phone.say({"type": "DeviceInfo", "deviceName": R.PHONE_NAME, "avatar": b64(landscape((540, 1170), 7, **PALETTES[0]), 85),
                         "phoneNumbers": [{"number": "+919000000001", "subscriptionId": 1, "index": 0}, {"number": "+919000000002", "subscriptionId": 2, "index": 1}]})
        await phone.say({"type": "BatteryState", "batteryLevel": 78, "isCharging": False})
        for i, name in enumerate(PEOPLE): await phone.say(contact(name, i+1))
        for n in reversed(NOTIFICATIONS): await phone.say(n)
        for i, (who, minutes, seconds, kind) in enumerate(reversed(CALLS)):
            await phone.say({"type": "CallLogInfo", "callLogId": i+1, "phoneNumber": number_of(who), "timestampMillis": NOW-minutes*MIN, "durationSeconds": seconds, "callType": kind})
        await phone.say({"type": "PlaybackInfo", "infoType": "PlaybackInfo", "source": "com.spotify.music", "trackTitle": "Midnight Drive", "artist": "Neon Coast",
                         "isPlaying": True, "position": 74000, "maxSeekTime": 213000, "thumbnail": b64(album_art()), "appName": "Spotify", "volume": 60,
                         "canPlay": True, "canPause": True, "canGoNext": True, "canGoPrevious": True, "canSeek": True})
        # Twice the size of a 1600 by 900 window, on a display at 200%.
        await shot("size|3232|1864"); await asyncio.sleep(3)

        await shot("page|Calls"); await asyncio.sleep(4); await save("Screenshot-Calls.png")
        await shot("page|Messages"); await asyncio.sleep(3); await shot("conv|1"); await asyncio.sleep(4); await save("Screenshot-Messages.png")
        await shot("page|Photos"); await photos("page")
        for _ in range(60):
            s = len(R.events()); Path(str(R.LOG)+".photos").write_text("state")
            if (await R.expect(r"PHOTOS\|.*", s)).split("|")[2] == "20": break
            await asyncio.sleep(.5)
        # Laid out again with every thumbnail there.
        await photos("open 3"); await asyncio.sleep(6); await save("Screenshot-Photos.png")

        await phone.say(R.call("InProgress", PEOPLE["Priya Sharma"][0], "Priya Sharma") | {"isOutgoing": True, "canControl": True})
        await R.expect(r"WINDOW\|.*", 0, 15); await asyncio.sleep(2); await shot("size|740|400|call"); await asyncio.sleep(3); await save("Screenshot-Call.png", "call")
        await phone.say(R.call("Ended", PEOPLE["Priya Sharma"][0])); server.cancel()

if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True); R.session(entry)
