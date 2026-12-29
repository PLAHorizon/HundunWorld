import struct, zlib, sys
src, dst = sys.argv[1], sys.argv[2]
data = open(src,'rb').read()
off = struct.unpack_from('<I', data, 10)[0]
w, h = struct.unpack_from('<ii', data, 18)
bpp = struct.unpack_from('<H', data, 28)[0]
topdown = h < 0
h = abs(h)
stride = ((w*bpp + 31)//32)*4
px = memoryview(data)[off:]
# box downscale 2x
ow, oh = w//2, h//2
rows = []
for y in range(oh):
    y0 = y*2; y1 = y0+1
    r0 = px[(y0*stride):(y0*stride+w*4)]
    r1 = px[(y1*stride):(y1*stride+w*4)]
    out = bytearray(ow*3+1)
    for x in range(ow):
        i0 = x*8; i1 = x*8+4
        b = (r0[i0]+r0[i1]+r1[i0]+r1[i1])>>2
        g = (r0[i0+1]+r0[i1+1]+r1[i0+1]+r1[i1+1])>>2
        r = (r0[i0+2]+r0[i1+2]+r1[i0+2]+r1[i1+2])>>2
        o = x*3+1
        out[o]=r; out[o+1]=g; out[o+2]=b
    rows.append(bytes(out))
def chunk(t, d):
    c = struct.pack('>I', len(d)) + t + d
    return c + struct.pack('>I', zlib.crc32(t+d) & 0xffffffff)
ihdr = struct.pack('>IIBBBBB', ow, oh, 8, 2, 0, 0, 0)
png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', ihdr) + chunk(b'IDAT', zlib.compress(b''.join(rows), 6)) + chunk(b'IEND', b'')
open(dst,'wb').write(png)
print('ok', ow, oh)
