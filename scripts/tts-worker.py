"""Read one UTF-8 JSON request. Write little-endian length-prefixed MP3 frames."""

import asyncio
import json
import struct
import sys
from urllib.request import getproxies, proxy_bypass

# These exit codes are the only error information exposed to EdgeTtsClient.
RUNTIME, DENIED, TIMEOUT, NETWORK, EMPTY, PROTOCOL = range(10, 16)


def speech_proxy():
    if proxy_bypass("speech.platform.bing.com"):
        return None
    proxies = getproxies()
    return proxies.get("wss") or proxies.get("https") or proxies.get("all")


async def synthesize(request, output, communicate):
    proxy = speech_proxy()
    for text in request["chunks"]:
        # The library escapes plain text. QuickTranslate owns the retry budget.
        reader = communicate(text, request["voice"], rate=request["rate"],
                             proxy=proxy, max_retries=0, receive_timeout=15)
        received = False
        async for message in reader.stream():
            if message["type"] == "audio" and message["data"]:
                output.write(struct.pack("<I", len(message["data"])))
                output.write(message["data"])
                output.flush()
                received = True
        if not received:
            return EMPTY
        # Segment completion gives the next connection its own idle deadline.
        output.write(struct.pack("<I", 0))
        output.flush()
    return 0


def main():
    try:
        import aiohttp
        import edge_tts
        from edge_tts import exceptions
        if sys.argv[1:] == ["--check"]:
            return 0
        request = json.load(sys.stdin.buffer)
    except (ImportError, OSError):
        return RUNTIME
    except ValueError:
        return PROTOCOL

    try:
        return asyncio.run(synthesize(request, sys.stdout.buffer, edge_tts.Communicate))
    except TimeoutError:
        return TIMEOUT
    except aiohttp.ClientResponseError as error:
        if error.status in (401, 403, 407):
            return DENIED
        return NETWORK if error.status in (408, 429) or error.status >= 500 else PROTOCOL
    except exceptions.NoAudioReceived:
        return EMPTY
    except (aiohttp.ClientError, exceptions.WebSocketError, exceptions.IncompleteAudio, OSError):
        return NETWORK
    except Exception:
        # Library exceptions may contain request data. Only return the category.
        return PROTOCOL


if __name__ == "__main__":
    sys.exit(main())
