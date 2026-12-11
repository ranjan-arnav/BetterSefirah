# Sefirah mobile data relay

The relay lets a paired PC and phone reach each other when they are on different networks. Both connect out to it, so neither needs a VPN, an open port or a shared Wi‑Fi. It forwards the encrypted Sefirah connection and keeps no history. The devices authenticate each other with the certificates they saved when they were paired, so the relay can't read or alter what it carries.

It carries notifications and their actions, SMS, clipboard text and images, calls with their controls, recent photos, the PC's power buttons, media controls, and volume. Pictures are sent small to save mobile data, except for the original of a photo that you save. Call audio stays on the phone, or uses Bluetooth calling on the PC when that works. MMS attachments, files, Android storage and screen mirroring use the local connection.

Use one relay for one paired PC and phone.

## Run it on Cloudflare

This needs Node.js 22 or later and a free Cloudflare account. Nothing has to stay running on the PC.

```powershell
powershell -ExecutionPolicy Bypass -File relay\cloudflare\setup.ps1
```

It asks you to sign in, deploys the relay to your account, and prints the relay code.

## Or run it on your own server

On an internet-reachable host with .NET 10:

```sh
dotnet publish -c Release -o out
dotnet out/Sefirah.Relay.dll --generate-token
SEFIRAH_RELAY_TOKEN='<generated token>' dotnet out/Sefirah.Relay.dll
```

It listens on `127.0.0.1:8787`, or on every interface at `PORT` when that is set. Put it behind an HTTPS reverse proxy with a publicly trusted certificate and WebSocket support, such as Caddy:

```caddy
relay.example.com {
    reverse_proxy 127.0.0.1:8787
}
```

The included `Dockerfile` listens on `8080`. Run a single instance. `GET /healthz` is a health check. The relay code is `wss://relay.example.com/sefirah#<generated token>`.

## Link the apps

1. Pair the PC and phone once on the same Wi‑Fi.
2. On Windows, open the device's settings, then **Addresses**, then **Mobile data relay**, and save the code. On Android, open the PC's **Device settings**, then **Mobile data relay**, and save the same code.
3. Leave Sefirah running on both. When the local connection is gone, they meet on the relay within a few seconds. When they share a network again, they switch back. If the phone is also paired with the PC in Bluetooth settings, they prefer Bluetooth over the relay while nearby.

**Disable relay** in either app clears the code and closes its relay connection.

## Test

`test_rooms.py` checks either version of the relay against its address and token:

```sh
python test_rooms.py ws://127.0.0.1:8787/sefirah <token>
```
