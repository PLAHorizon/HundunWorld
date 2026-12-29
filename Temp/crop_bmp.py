import struct, zlib, sys
src, dst, x0, y0, w, h = sys.argv[1], sys.argv[2], *map(int, sys.argv[3:7])
data = open(src,'rb').read()
off = struct.unpack_from('<I', data, 10)[0]
W, H = struct.unpack_from('<ii', data, 18)
H = abs(H)
stride = W*4
px = memoryview(data)[off:]
rows = []
for y in range(y0, y0+h):
    src_row = px[y*stride:(y+1)*stride]
    row = bytearray(w*3+1)
    for x in range(w):
        i = (x0+x)*4
        o = x*3+1
        row[o] = src_row[i+2]; row[o+1] = src_row[i+1]; row[o+2] = src_row[i]
    rows.append(bytes(row))
def chunk(t, d):
    return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t+d) & 0xffffffff)
ihdr = struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)
png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', ihdr) + chunk(b'IDAT', zlib.compress(b''.join(rows), 6)) + chunk(b'IEND', b'')
open(dst,'wb').write(png)
print('ok')
