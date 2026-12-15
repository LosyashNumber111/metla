"""Ad-hoc подпись Mach-O (как подпись линкера ld64), чтобы arm64-сборку можно было запустить на Mac.
macOS на Apple Silicon не запускает неподписанный arm64-код, а .NET SDK 7 на Windows подписывать не умеет.
Подпись: SuperBlob с одним CodeDirectory (SHA-256, страницы по 4 КБ, флаги adhoc|linker-signed)."""
import hashlib, struct, sys

MH_MAGIC_64 = 0xFEEDFACF
FAT_MAGIC = 0xCAFEBABE
LC_SEGMENT_64 = 0x19
LC_CODE_SIGNATURE = 0x1D
CS_ADHOC, CS_LINKER_SIGNED = 0x2, 0x20000
CPU_ARM64 = 0x0100000C
PAGE = 4096


def _cmds(d):
    magic, cpu, sub, ftype, ncmds, sizeofcmds, flags, _ = struct.unpack_from('<IiiIIIII', d, 0)
    assert magic == MH_MAGIC_64, 'not a 64-bit little-endian Mach-O'
    off = 32
    for _ in range(ncmds):
        cmd, size = struct.unpack_from('<II', d, off)
        yield off, cmd, size
        off += size


def info(d):
    """Возвращает (cpu, filetype, codesig(dataoff,size)|None, segments)."""
    cpu, ftype = struct.unpack_from('<iI', d, 4)[0], struct.unpack_from('<I', d, 12)[0]
    sig, segs = None, {}
    for off, cmd, size in _cmds(d):
        if cmd == LC_CODE_SIGNATURE:
            sig = struct.unpack_from('<II', d, off + 8)
        elif cmd == LC_SEGMENT_64:
            name = d[off + 8:off + 24].rstrip(b'\0').decode()
            vmaddr, vmsize, fileoff, filesize = struct.unpack_from('<QQQQ', d, off + 24)
            segs[name] = (off, vmaddr, vmsize, fileoff, filesize)
    return cpu, ftype, sig, segs


def code_directory(d, limit, ident, exec_base, exec_limit, main):
    nslots = (limit + PAGE - 1) // PAGE
    hashes = b''.join(hashlib.sha256(d[i * PAGE:min((i + 1) * PAGE, limit)]).digest() for i in range(nslots))
    ident = ident.encode() + b'\0'
    hdr = 88
    hash_off = hdr + len(ident)
    length = hash_off + len(hashes)
    cd = struct.pack('>IIIIIIIII', 0xFADE0C02, length, 0x20400, CS_ADHOC | CS_LINKER_SIGNED, hash_off, hdr, 0, nslots, limit)
    cd += struct.pack('>BBBBI', 32, 2, 0, 12, 0)          # hashSize, SHA-256, platform, log2(page), spare2
    cd += struct.pack('>IIIQ', 0, 0, 0, 0)               # scatter, team, spare3, codeLimit64
    cd += struct.pack('>QQQ', exec_base, exec_limit, 1 if main else 0)
    assert len(cd) == hdr
    return cd + ident + hashes


def superblob(cd):
    return struct.pack('>III', 0xFADE0CC0, 12 + 8 + len(cd), 1) + struct.pack('>II', 0, 20) + cd


def sign_thin(d, ident):
    d = bytearray(d)
    cpu, ftype, sig, segs = info(d)
    ncmds, sizeofcmds = struct.unpack_from('<II', d, 16)
    if sig:
        d = d[:sig[0]]
        lc = next(o for o, c, _ in _cmds(d) if c == LC_CODE_SIGNATURE)
    else:
        lc = 32 + sizeofcmds
        first = min(f for (_, _, _, f, fs) in segs.values() if fs and f) if segs else 0
        text = segs['__TEXT']
        sect_min = min([struct.unpack_from('<I', d, text[0] + 72 + 80 * i + 48)[0] for i in range(struct.unpack_from('<I', d, text[0] + 64)[0])] or [first])
        assert lc + 16 <= sect_min and not any(d[lc:lc + 16]), 'no room for LC_CODE_SIGNATURE'
        struct.pack_into('<II', d, 16, ncmds + 1, sizeofcmds + 16)
        struct.pack_into('<IIII', d, lc, LC_CODE_SIGNATURE, 16, 0, 0)
    link = info(d)[3]['__LINKEDIT']
    sigoff = (len(d) + 15) // 16 * 16
    d += b'\0' * (sigoff - len(d))
    text = info(d)[3]['__TEXT']
    nslots = (sigoff + PAGE - 1) // PAGE
    size = 20 + 88 + len(ident) + 1 + nslots * 32
    size = (size + 15) // 16 * 16
    struct.pack_into('<II', d, lc + 8, sigoff, size)
    loff, vmaddr, vmsize, fileoff, _ = link
    filesize = sigoff + size - fileoff
    struct.pack_into('<QQ', d, loff + 32, (filesize + 0x3FFF) // 0x4000 * 0x4000, fileoff)
    struct.pack_into('<Q', d, loff + 48, filesize)
    blob = superblob(code_directory(bytes(d), sigoff, ident, text[3], text[4], ftype == 2))
    return bytes(d) + blob + b'\0' * (size - len(blob))


def sign(path, ident, only_arm64=True):
    d = open(path, 'rb').read()
    if struct.unpack_from('>I', d, 0)[0] == FAT_MAGIC:
        n = struct.unpack_from('>I', d, 4)[0]
        archs = [struct.unpack_from('>iiIII', d, 8 + 20 * i) for i in range(n)]
        slices = []
        for cpu, sub, off, size, align in archs:
            s = d[off:off + size]
            slices.append((cpu, sub, align, sign_thin(s, ident) if (cpu == CPU_ARM64 or not only_arm64) else s))
        out = bytearray(struct.pack('>I', FAT_MAGIC) + struct.pack('>I', n))
        pos = 8 + 20 * n
        offs = []
        for cpu, sub, align, s in slices:
            pos = (pos + (1 << align) - 1) // (1 << align) * (1 << align)
            offs.append(pos)
            pos += len(s)
        for (cpu, sub, align, s), o in zip(slices, offs):
            out += struct.pack('>iiIII', cpu, sub, o, len(s), align)
        for (cpu, sub, align, s), o in zip(slices, offs):
            out += b'\0' * (o - len(out)) + s
        d2 = bytes(out)
    else:
        cpu = struct.unpack_from('<i', d, 4)[0]
        d2 = sign_thin(d, ident) if (cpu == CPU_ARM64 or not only_arm64) else d
    open(path, 'wb').write(d2)


def describe(path):
    d = open(path, 'rb').read()
    res = []
    if struct.unpack_from('>I', d, 0)[0] == FAT_MAGIC:
        n = struct.unpack_from('>I', d, 4)[0]
        for i in range(n):
            cpu, sub, off, size, align = struct.unpack_from('>iiIII', d, 8 + 20 * i)
            res.append((hex(cpu), info(d[off:off + size])[2], d[off:off + size]))
    else:
        res.append((hex(struct.unpack_from('<i', d, 4)[0]), info(d)[2], d))
    return res


def verify(path):
    """Проверка, как у ядра: хеш каждой страницы до codeLimit совпадает с CodeDirectory."""
    ok = True
    for cpu, sig, d in describe(path):
        if not sig:
            print(f'  {cpu}: unsigned'); ok = ok and cpu != hex(CPU_ARM64); continue
        blob = d[sig[0]:sig[0] + sig[1]]
        magic, length, count = struct.unpack_from('>III', blob, 0)
        assert magic == 0xFADE0CC0
        for i in range(count):
            typ, off = struct.unpack_from('>II', blob, 12 + 8 * i)
            if typ != 0: continue
            cd = blob[off:]
            m, l, ver, flags, hoff, ioff, nspec, ncode, limit = struct.unpack_from('>IIIIIIIII', cd, 0)
            hsize, htype, _, pshift = struct.unpack_from('>BBBB', cd, 36)
            ps = 1 << pshift
            algo = hashlib.sha256 if htype == 2 else hashlib.sha1
            bad = sum(1 for k in range(ncode) if algo(d[k * ps:min((k + 1) * ps, limit)]).digest()[:hsize] != cd[hoff + k * hsize:hoff + (k + 1) * hsize])
            ident = cd[ioff:cd.index(b'\0', ioff)].decode()
            print(f'  {cpu}: CodeDirectory v{ver:x} flags={flags:#x} id={ident} pages={ncode} limit={limit} bad_pages={bad}')
            ok = ok and bad == 0 and limit == sig[0]
    return ok


if __name__ == '__main__':
    if sys.argv[1] == 'sign':
        sign(sys.argv[2], sys.argv[3])
    else:
        sys.exit(0 if all(verify(p) for p in sys.argv[2:]) else 1)
