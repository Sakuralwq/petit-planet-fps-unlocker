"""Recompress classic, single-disk archives created by package.ps1.
Keep the smallest verified Deflate stream per member. The existing package
validator independently re-reads every output entry against the frozen Stage.
"""
from pathlib import Path
import zopfli, zopfli.zlib, time
import csv, hashlib, io, struct, sys, zipfile, zlib

def require(value, label):
    if not value:
        raise ValueError(label)

def run(src, manifest, out):
    require(zopfli.__version__ == "0.4.3", "Expected build dependency zopfli 0.4.3")
    begin=time.perf_counter()
    with open(manifest, encoding="utf-8-sig", newline="") as f:
        expected = {r['Path']:(int(r['Bytes']),r['SHA256'].lower()) for r in csv.DictReader(f)}
    require(src.stat().st_size < 128*1024**2, "archive cap")
    data = src.read_bytes()
    print("input",len(data),hashlib.sha256(data).hexdigest())
    # Only patch compressed sizes, local offsets and central-directory start.
    # Reject nonstandard layouts, extra fields, descriptors, signatures or comments.
    disk, cd_disk, n, total, size, ptr, comment = struct.unpack_from("<4x4H2IH",data,len(data)-22)
    require(data[-22:-18]==b'PK\x05\x06' and not (disk or cd_disk or comment) and
            n==total and 0<n<256 and size+ptr==len(data)-22, "classic ZIP required")
    body, cd = bytearray(), bytearray(data[ptr:])
    j = offset = matches = raw_n = old_n = new_n = 0
    with zipfile.ZipFile(io.BytesIO(data)) as a:
        items = a.infolist()
        require(len(items)==n and len({x.filename.casefold() for x in items})==n and
                sum(x.file_size for x in items)<128*1024**2, "entry count, collision or size")
        for x in items:
            name = x.filename
            require(x.header_offset==offset and x.flag_bits & ~0x806==0 and x.compress_type==8
                    and not x.is_dir() and not x.extra and not x.comment and
                    name==x.orig_filename and not (set(name)&set('\\:')) and
                    all(s not in ("",".","..") for s in name.split('/')), "unexpected entry")
            require(data[offset:offset+4]==b'PK\x03\x04' and cd[j:j+4]==b'PK\x01\x02', "signature")
            length, extra = struct.unpack_from("<HH",data,offset+26)
            require(extra==0 and struct.unpack_from("<HHH",cd,j+28)==(length,0,0)
                    and data[offset+4:offset+30]==cd[j+6:j+32]
                    and data[offset+30:offset+30+length]==cd[j+46:j+46+length],"header")
            raw = a.read(x)
            digest = hashlib.sha256(raw).hexdigest()
            match = expected.get(name)==(len(raw),digest)
            require(match,"input does not match stage")
            start = offset+30+length
            stock = data[start:start+x.compress_size]
            alt = zlib.compress(raw,9)[2:-4]
            dense = zopfli.zlib.compress(raw,numiterations=2)[2:-4]
            stream = min((stock,alt,dense),key=len)
            print('bytes',name,len(stock),len(alt),len(dense),len(stream),flush=True)
            require(zlib.decompress(stream,-15)==raw, "inflate mismatch")
            struct.pack_into("<I",cd,j+42,len(body))
            struct.pack_into("<I",cd,j+20,len(stream))
            header = bytearray(data[offset:start])
            struct.pack_into("<I",header,18,len(stream))
            body += header + stream
            j += 46+length
            offset = start+x.compress_size
            if match:
                matches += 1
                raw_n += len(raw)
                old_n += x.compress_size
                new_n += len(stream)
            print("match" if match else "other",name,len(raw),x.compress_size,len(stream),digest)
        require(j==size and offset==ptr, "layout mismatch")
        struct.pack_into("<I",cd,len(cd)-6,len(body))
        result = bytes(body+cd)
        with zipfile.ZipFile(io.BytesIO(result)) as b:
            require(a.namelist()==b.namelist() and all(a.read(k)==b.read(k) for k in a.namelist()),"roundtrip")
    require(matches==len(expected),"count")
    print("seconds",time.perf_counter()-begin)
    print("matched",matches,"of",len(expected),"raw",raw_n,"before",old_n,"after",new_n,"saved",old_n-new_n)
    print("whole_archive",len(result),"saved",len(data)-len(result),hashlib.sha256(result).hexdigest())
    require(len(result)<=len(data),"unexpected growth")
    with out.open("xb") as f:
        f.write(result)
    require(out.read_bytes()==result,"disk mismatch")

if __name__=="__main__":
    run(Path(sys.argv[1]),Path(sys.argv[2]),Path(sys.argv[3]))
