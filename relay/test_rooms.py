"""Checks how a running relay pairs, replaces and releases devices.

    python test_rooms.py ws://127.0.0.1:8787/sefirah <token>
"""
import asyncio
import os
import sys

from websockets.asyncio.client import connect
from websockets.exceptions import ConnectionClosed, InvalidStatus

URL, TOKEN = sys.argv[1:3]


def join(role, token=TOKEN):
    return connect(f"{URL}/{role}", additional_headers={"Authorization": "Bearer " + token}, close_timeout=1)


async def receive(socket, timeout=5):
    return await asyncio.wait_for(socket.recv(), timeout)


async def assert_closed(socket):
    try:
        unexpected = await receive(socket, 10)
    except ConnectionClosed:
        return
    if isinstance(unexpected, str) and unexpected != "ready":
        return  # The apps leave on any other text.
    raise AssertionError(f"Expected the relay to close the connection, got {unexpected!r}")


async def assert_bridged(desktop, phone):
    assert await receive(desktop) == await receive(phone) == "ready"
    await asyncio.gather(desktop.send(b"from desktop"), phone.send(b"from phone"))
    assert await receive(phone) == b"from desktop"
    assert await receive(desktop) == b"from phone"


async def rejects_bad_requests():
    for role, token, status in (("phone", "z" * 43, 401), ("phone", "", 401), ("tablet", TOKEN, 404)):
        try:
            async with join(role, token):
                raise AssertionError(f"{role} joined with status {status} expected")
        except InvalidStatus as exc:
            assert exc.response.status_code == status, exc.response.status_code


async def bridges_in_either_order():
    for first in ("desktop", "phone"):
        second = "phone" if first == "desktop" else "desktop"
        async with join(first) as a:
            await asyncio.sleep(0.2)
            async with join(second) as b:
                await assert_bridged(*((a, b) if first == "desktop" else (b, a)))


async def large_transfer_stays_in_order():
    payload = os.urandom(4 * 1024 * 1024)
    async with join("desktop") as desktop, join("phone") as phone:
        await assert_bridged(desktop, phone)

        async def upload():
            for start in range(0, len(payload), 16384):
                await phone.send(payload[start:start + 16384])

        async def download():
            data = bytearray()
            while len(data) < len(payload):
                data.extend(await receive(desktop, 20))
            return bytes(data)

        _, received = await asyncio.gather(upload(), download())
        assert received == payload


async def peer_leaving_closes_the_other():
    async with join("desktop") as desktop:
        async with join("phone") as phone:
            await assert_bridged(desktop, phone)
        await assert_closed(desktop)


async def leaving_while_waiting_frees_the_slot():
    async with join("phone"):
        await asyncio.sleep(0.2)
    await asyncio.sleep(0.3)
    async with join("desktop") as desktop, join("phone") as phone:
        await assert_bridged(desktop, phone)


async def rejoining_replaces_a_stale_connection():
    async with join("desktop") as desktop, join("phone") as stale:
        await assert_bridged(desktop, stale)
        # The phone moved to another network. Its old connection is still open as far as the relay knows.
        async with join("phone") as phone:
            await assert_closed(stale)
            await assert_closed(desktop)
            async with join("desktop") as desktop_again:
                await assert_bridged(desktop_again, phone)


async def rejoining_while_waiting_replaces():
    async with join("phone") as stale, join("phone") as phone:
        await assert_closed(stale)
        async with join("desktop") as desktop:
            await assert_bridged(desktop, phone)


async def waits_a_long_time():
    async with join("phone") as phone:
        await asyncio.sleep(40)
        async with join("desktop") as desktop:
            await assert_bridged(desktop, phone)


async def main():
    for check in (rejects_bad_requests, bridges_in_either_order, large_transfer_stays_in_order,
                  peer_leaving_closes_the_other, leaving_while_waiting_frees_the_slot,
                  rejoining_replaces_a_stale_connection, rejoining_while_waiting_replaces, waits_a_long_time):
        await check()
        await asyncio.sleep(0.3)
        print("PASS", check.__name__)


asyncio.run(main())
