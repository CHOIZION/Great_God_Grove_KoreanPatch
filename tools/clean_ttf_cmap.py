import os, struct, sys

def calc_checksum(data: bytes) -> int:
    pad = (4 - (len(data) % 4)) % 4
    padded = data + b'\x00' * pad
    vals = struct.unpack(f'>{len(padded)//4}I', padded)
    return sum(vals) & 0xFFFFFFFF

def build_cmap_format4(cp_to_gid: dict) -> bytes:
    # Filter BMP only (<= 0xFFFF) and non-zero gid
    items = sorted((cp, gid) for cp, gid in cp_to_gid.items() if 0 <= cp <= 0xFFFF and gid > 0)
    # Group contiguous codepoints where gid also increments by 1 (delta constant!)
    segs = []
    for cp, gid in items:
        if segs and cp == segs[-1][1] + 1 and gid == segs[-1][2] + (cp - segs[-1][0]):
            segs[-1] = (segs[-1][0], cp, segs[-1][2])
        else:
            segs.append((cp, cp, gid))
    # Add required sentinel segment 0xFFFF..0xFFFF delta=1
    segs.append((0xFFFF, 0xFFFF, 0))
    seg_count = len(segs)
    seg_count_x2 = seg_count * 2
    entry_sel = 0
    search_range = 1
    while search_range * 2 <= seg_count:
        search_range *= 2
        entry_sel += 1
    search_range *= 2
    range_shift = seg_count_x2 - search_range

    end_codes = []
    start_codes = []
    id_deltas = []
    id_range_offsets = []
    for s, e, g0 in segs:
        start_codes.append(s)
        end_codes.append(e)
        if s == 0xFFFF and e == 0xFFFF:
            id_deltas.append(1)
        else:
            delta = (g0 - s) & 0xFFFF
            if delta >= 0x8000:
                delta -= 0x10000
            id_deltas.append(delta)
        id_range_offsets.append(0)

    body = (
        struct.pack(f'>{seg_count}H', *end_codes)
        + struct.pack('>H', 0)  # reservedPad
        + struct.pack(f'>{seg_count}H', *start_codes)
        + struct.pack(f'>{seg_count}h', *id_deltas)
        + struct.pack(f'>{seg_count}H', *id_range_offsets)
    )
    length = 14 + len(body)
    header = struct.pack('>HHHHHHH', 4, length, 0, seg_count_x2, search_range, entry_sel, range_shift)
    return header + body

def build_cmap_format12(cp_to_gid: dict) -> bytes:
    items = sorted((cp, gid) for cp, gid in cp_to_gid.items() if gid > 0)
    groups = []
    for cp, gid in items:
        if groups and cp == groups[-1][1] + 1 and gid == groups[-1][2] + (cp - groups[-1][0]):
            groups[-1] = (groups[-1][0], cp, groups[-1][2])
        else:
            groups.append((cp, cp, gid))
    body = b''.join(struct.pack('>III', s, e, g) for s, e, g in groups)
    length = 16 + len(body)
    header = struct.pack('>HHIII', 12, 0, length, 0, len(groups))
    return header + body

def clean_ttf(src_path: str, dst_path: str):
    data = open(src_path, 'rb').read()
    sfnt_ver, num_tables, sr, es, rs = struct.unpack('>IHHHH', data[:12])
    tables = {}
    table_order = []
    for i in range(num_tables):
        off = 12 + i * 16
        tag = data[off:off+4].decode('latin1')
        csum, t_off, t_len = struct.unpack('>III', data[off+4:off+16])
        tables[tag] = data[t_off:t_off+t_len]
        table_order.append(tag)

    head = bytearray(tables['head'])
    index_to_loc_fmt = struct.unpack('>h', head[50:52])[0]
    num_glyphs = struct.unpack('>H', tables['maxp'][4:6])[0]
    loca = tables['loca']
    if index_to_loc_fmt == 0:
        locs = [x * 2 for x in struct.unpack(f'>{num_glyphs+1}H', loca[:2*(num_glyphs+1)])]
    else:
        locs = list(struct.unpack(f'>{num_glyphs+1}I', loca[:4*(num_glyphs+1)]))

    # Parse existing cmap
    cmap = tables['cmap']
    num_sub = struct.unpack('>H', cmap[2:4])[0]
    cp_to_gid = {}
    for i in range(num_sub):
        so = 4 + i * 8
        plat, enc, sub_off = struct.unpack('>HHI', cmap[so:so+8])
        fmt = struct.unpack('>H', cmap[sub_off:sub_off+2])[0]
        if fmt == 4:
            seg_count = struct.unpack('>H', cmap[sub_off+6:sub_off+8])[0] // 2
            end_codes = struct.unpack(f'>{seg_count}H', cmap[sub_off+14:sub_off+14+2*seg_count])
            s_off = sub_off + 16 + 2*seg_count
            start_codes = struct.unpack(f'>{seg_count}H', cmap[s_off:s_off+2*seg_count])
            d_off = s_off + 2*seg_count
            deltas = struct.unpack(f'>{seg_count}h', cmap[d_off:d_off+2*seg_count])
            ro_off = d_off + 2*seg_count
            ros = struct.unpack(f'>{seg_count}H', cmap[ro_off:ro_off+2*seg_count])
            for idx in range(seg_count):
                s, e, d, ro = start_codes[idx], end_codes[idx], deltas[idx], ros[idx]
                if s == 0xFFFF and e == 0xFFFF: continue
                for cp in range(s, e + 1):
                    if ro == 0:
                        gid = (cp + d) & 0xFFFF
                    else:
                        addr = ro_off + idx*2 + ro + (cp - s)*2
                        gid = struct.unpack('>H', cmap[addr:addr+2])[0]
                        if gid != 0:
                            gid = (gid + d) & 0xFFFF
                    if gid != 0:
                        cp_to_gid[cp] = gid
        elif fmt == 12:
            n_groups = struct.unpack('>I', cmap[sub_off+12:sub_off+16])[0]
            for g in range(n_groups):
                go = sub_off + 16 + g * 12
                s, e, sg = struct.unpack('>III', cmap[go:go+12])
                for cp in range(s, e + 1):
                    gid = sg + (cp - s)
                    if gid != 0:
                        cp_to_gid[cp] = gid

    # Keep whitespace chars (0x20, 0xA0, 0x09, 0x0A, 0x0D) + ONLY glyphs with non-empty contours (glyf_len > 0)
    KEEP_EMPTY = {0x0020, 0x00A0, 0x2000, 0x2001, 0x2002, 0x2003, 0x2009, 0x3000}
    cleaned = {}
    dropped_hangul = 0
    kept_hangul = 0
    for cp, gid in cp_to_gid.items():
        glen = (locs[gid+1] - locs[gid]) if (0 <= gid < num_glyphs) else 0
        if glen > 0 or cp in KEEP_EMPTY:
            cleaned[cp] = gid
            if 0xAC00 <= cp <= 0xD7A3:
                kept_hangul += 1
        else:
            if 0xAC00 <= cp <= 0xD7A3:
                dropped_hangul += 1

    print(f'Original cmap: {len(cp_to_gid)} codepoints -> Cleaned cmap: {len(cleaned)} codepoints')
    print(f'Hangul kept (drawn): {kept_hangul} | Hangul dropped (empty dummy): {dropped_hangul}')

    sub4 = build_cmap_format4(cleaned)
    sub12 = build_cmap_format12(cleaned)
    # 4 subtable records: (0,3)->fmt4, (0,4)->fmt12, (3,1)->fmt4, (3,10)->fmt12
    # Pad sub4 to 4-byte boundary
    if len(sub4) % 4:
        sub4 += b'\x00' * (4 - (len(sub4) % 4))
    off4 = 4 + 4 * 8
    off12 = off4 + len(sub4)
    new_cmap = (
        struct.pack('>HH', 0, 4)
        + struct.pack('>HHI', 0, 3, off4)
        + struct.pack('>HHI', 0, 4, off12)
        + struct.pack('>HHI', 3, 1, off4)
        + struct.pack('>HHI', 3, 10, off12)
        + sub4
        + sub12
    )
    tables['cmap'] = new_cmap

    # Zero head.checkSumAdjustment before assembling
    struct.pack_into('>I', head, 8, 0)
    tables['head'] = bytes(head)

    # Assemble OpenType file (tables sorted alphabetically by tag per spec)
    sorted_tags = sorted(tables.keys())
    nt = len(sorted_tags)
    es2 = 0
    sr2 = 1
    while sr2 * 2 <= nt:
        sr2 *= 2
        es2 += 1
    sr2 *= 16
    rs2 = nt * 16 - sr2

    header_bytes = struct.pack('>IHHHH', sfnt_ver, nt, sr2, es2, rs2)
    cur_off = 12 + nt * 16
    dir_entries = []
    body_chunks = []
    head_file_off = None
    for tag in sorted_tags:
        tdata = tables[tag]
        csum = calc_checksum(tdata)
        if tag == 'head':
            head_file_off = cur_off
        dir_entries.append(struct.pack('>4sIII', tag.encode('latin1'), csum, cur_off, len(tdata)))
        pad = (4 - (len(tdata) % 4)) % 4
        body_chunks.append(tdata + b'\x00' * pad)
        cur_off += len(tdata) + pad

    out = bytearray(header_bytes + b''.join(dir_entries) + b''.join(body_chunks))
    full_csum = calc_checksum(bytes(out))
    adj = (0xB1B0AFBA - full_csum) & 0xFFFFFFFF
    struct.pack_into('>I', out, head_file_off + 8, adj)

    # Verify final checksum == 0xB1B0AFBA!
    verify_csum = calc_checksum(bytes(out))
    assert verify_csum == 0xB1B0AFBA, f'Checksum mismatch: {hex(verify_csum)}'

    open(dst_path, 'wb').write(out)
    print(f'Wrote spec-compliant clean TTF: {dst_path} ({len(out):,} bytes, checkSum=0x{verify_csum:08X})')

if __name__ == '__main__':
    if len(sys.argv) != 3:
        print('Usage: python clean_ttf_cmap.py <input.ttf> <output.ttf>')
        sys.exit(1)
    clean_ttf(sys.argv[1], sys.argv[2])
