"""Compress the built FPS agent DLL into the embedded LZ4-block-style resource.

Output format (little endian):
  u32 raw_len, then greedy LZ4 sequences (token, literal-length extension, literals,
  2-byte offset, match-length extension, ending with a literal-only sequence).
Also writes the uppercase SHA-256 of the *uncompressed* DLL for host-side verification.
"""
from pathlib import Path
import hashlib
import struct
import sys

MIN_MATCH = 4
MAX_DISTANCE = 65535


def lz4_compress(data: bytes) -> bytes:
    n = len(data)
    out = bytearray(struct.pack("<I", n))
    table = {}
    literals = bytearray()
    i = 0
    while i + MIN_MATCH <= n:
        key = data[i:i + MIN_MATCH]
        prev = table.get(key)
        table[key] = i
        if prev is not None and 0 < i - prev <= MAX_DISTANCE:
            mlen = MIN_MATCH
            while i + mlen < n and data[prev + mlen] == data[i + mlen] and mlen < 65535:
                mlen += 1
            litlen = len(literals)
            token = (min(litlen, 15) << 4) | min(mlen - MIN_MATCH, 15)
            out.append(token)
            if litlen >= 15:
                extra = litlen - 15
                while extra >= 255:
                    out.append(255)
                    extra -= 255
                out.append(extra)
            out.extend(literals)
            offset = i - prev
            out.extend(struct.pack("<H", offset))
            m_extra = mlen - MIN_MATCH
            if m_extra >= 15:
                extra = m_extra - 15
                while extra >= 255:
                    out.append(255)
                    extra -= 255
                out.append(extra)
            for j in range(i + 1, min(i + mlen, n - MIN_MATCH + 1)):
                table[data[j:j + MIN_MATCH]] = j
            literals.clear()
            i += mlen
        else:
            literals.append(data[i])
            i += 1
    literals.extend(data[i:])
    litlen = len(literals)
    out.append(min(litlen, 15) << 4)
    if litlen >= 15:
        extra = litlen - 15
        while extra >= 255:
            out.append(255)
            extra -= 255
        out.append(extra)
    out.extend(literals)
    return bytes(out)


def decompress(blob: bytes) -> bytes:
    raw_len = struct.unpack_from("<I", blob, 0)[0]
    out = bytearray()
    i = 4
    while i < len(blob):
        token = blob[i]
        i += 1
        litlen = token >> 4
        if litlen == 15:
            while True:
                b = blob[i]
                i += 1
                litlen += b
                if b != 255:
                    break
        out.extend(blob[i:i + litlen])
        i += litlen
        if i >= len(blob):
            break
        offset = struct.unpack_from("<H", blob, i)[0]
        i += 2
        if offset == 0 or offset > len(out):
            raise ValueError("bad offset")
        mlen = (token & 15) + MIN_MATCH
        if (token & 15) == 15:
            while True:
                b = blob[i]
                i += 1
                mlen += b
                if b != 255:
                    break
        for _ in range(mlen):
            out.append(out[-offset])
    if len(out) != raw_len:
        raise ValueError(f"length mismatch {len(out)} != {raw_len}")
    return bytes(out)


def main():
    if len(sys.argv) != 4:
        raise SystemExit("usage: pack-fps-agent.py <dll> <blob-out> <sha256-out>")
    dll = Path(sys.argv[1]).read_bytes()
    if len(dll) < 1024 or dll[:2] != b"MZ":
        raise SystemExit("invalid agent DLL")
    pe = struct.unpack_from("<I", dll, 0x3C)[0]
    if dll[pe:pe + 4] != b"PE\0\0" or struct.unpack_from("<H", dll, pe + 4)[0] != 0x8664:
        raise SystemExit("agent DLL must be x64 PE")
    blob = lz4_compress(dll)
    if decompress(blob) != dll:
        raise SystemExit("compression self-check failed")
    Path(sys.argv[2]).write_bytes(blob)
    Path(sys.argv[3]).write_text(hashlib.sha256(dll).hexdigest().upper(), encoding="ascii")
    print(f"FPS agent packed: raw={len(dll)} B compressed={len(blob)} B sha256={hashlib.sha256(dll).hexdigest().upper()}")


if __name__ == "__main__":
    main()
