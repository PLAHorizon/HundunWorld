import math
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

W, H = 1920, 1080
def hx(s):
    s=s.lstrip('#'); return tuple(int(s[i:i+2],16) for i in (0,2,4))
def lerp(a,b,t): return tuple(a[i]+(b[i]-a[i])*t for i in range(3))

def massif(x, cx, h, wl, wr, shape=2.0):
    dx=x-cx; w=wl if dx<0 else wr
    if w<=0: return 0.0
    u=abs(dx)/w
    if u>=1.0: return 0.0
    return h*((1.0-u**shape)**1.02)

def ridged(x,f,ph): return 1.0-abs(math.sin(x*f+ph))

def ridged_fbm(x, seed):
    h=0.0; amp=0.52; freq=8.0
    for o in range(4):
        n=1.0-abs(math.sin(x*freq+seed*(o+1)*1.7))
        n*=0.82+0.18*math.sin(x*freq*2.31+seed*3.1+o*1.3)
        h+=amp*n
        freq*=2.13; amp*=0.5
    return h

def layer_profile(x, spec, seed):
    base=spec['base']
    env=0.0
    for pk in spec['peaks']:
        cx,top,wl,wr,shape=pk
        env=max(env, massif(x,cx,base-top,wl,wr,shape))
    crest=0.62+0.45*ridged_fbm(x+0.13*spec.get('shift',0), seed*spec.get('nscale',1.0))
    y=base-env*crest
    y+=0.006*math.sin(x*5.9+seed)+0.003*math.sin(x*13.7+seed*2.0)
    return y

def cloud_profile(x, spec, seed):
    y=spec['level']
    for (cx,rise,wl,wr,shape) in spec['lumps']:
        y-=massif(x,cx,rise,wl,wr,shape)
    y+=0.008*math.sin(x*23+seed)+0.006*math.sin(x*41+seed*2)+0.004*math.sin(x*67+seed*3)
    return y

LAYERS=[
    dict(name='L0',base=0.64,rough=0.030,nscale=0.75,
        peaks=[(0.05,0.50,0.16,0.20,2.1),(0.24,0.47,0.13,0.16,1.9),(0.43,0.51,0.12,0.14,2.0),
               (0.60,0.46,0.12,0.16,1.9),(0.80,0.44,0.14,0.17,2.0),(0.99,0.48,0.13,0.11,2.1)],
        top=hx('#C0D4D3'),bottom=hx('#DAE6E3'),falloff=1.4),
    dict(name='L1',base=0.72,rough=0.040,nscale=0.9,
        peaks=[(0.09,0.57,0.095,0.13,1.9),(0.31,0.55,0.11,0.12,2.0),
               (0.46,0.50,0.085,0.13,1.8),(0.62,0.47,0.095,0.13,1.9),
               (0.80,0.455,0.11,0.11,2.0),(0.95,0.41,0.085,0.11,1.8)],
        top=hx('#8CAFB2'),bottom=hx('#D5E4E1'),falloff=1.8),
    dict(name='L2',base=0.80,rough=0.050,nscale=1.05,
        peaks=[(0.27,0.60,0.10,0.11,1.9),(0.42,0.505,0.08,0.11,1.8),
               (0.58,0.49,0.085,0.10,1.9),(0.72,0.44,0.095,0.105,1.8),
               (0.88,0.395,0.09,0.115,1.8)],
        top=hx('#78A7A7'),bottom=hx('#D9E8E5'),falloff=2.0),
    dict(name='L3',base=0.86,rough=0.060,nscale=1.2,
        peaks=[(0.03,0.685,0.09,0.105,1.9),(0.12,0.665,0.065,0.065,1.8),
               (0.36,0.585,0.11,0.12,2.0),
               (0.44,0.445,0.095,0.125,1.8),
               (0.635,0.40,0.095,0.13,1.85),
               (0.795,0.345,0.09,0.13,1.75),
               (0.945,0.40,0.085,0.11,1.85)],
        top=hx('#1E3A3B'),bottom=hx('#CDE1DE'),falloff=2.7),
    dict(name='L4',base=0.93,rough=0.050,nscale=1.2,
        peaks=[(0.34,0.735,0.075,0.095,1.9),
               (0.575,0.685,0.08,0.10,1.9),
               (0.74,0.695,0.075,0.095,1.9),(0.89,0.715,0.08,0.095,1.9)],
        top=hx('#35696B'),bottom=hx('#D4E6E3'),falloff=2.3),
    dict(name='L5',base=1.15,rough=0.045,nscale=1.2,
        peaks=[(0.02,0.855,0.115,0.135,2.0),(0.13,0.91,0.065,0.095,1.9),
               (0.73,1.0,0.125,0.155,2.0),(0.95,0.885,0.095,0.165,1.9)],
        top=hx('#14282A'),bottom=hx('#A6C5C5'),falloff=3.0),
]
CLOUDS=[
    dict(after=3, level=0.735, blur=0.020, color_top=hx('#F3F8F6'), color_bot=hx('#DCEAE7'), lane=0.90,
        lumps=[(0.05,0.06,0.14,0.16,2.0),(0.26,0.075,0.13,0.14,2.1),(0.44,0.055,0.15,0.12,2.0),
               (0.62,0.07,0.14,0.16,2.1),(0.83,0.06,0.16,0.14,2.0),(1.0,0.07,0.12,0.12,2.0)]),
    dict(after=4, level=0.855, blur=0.022, color_top=hx('#F8FBFA'), color_bot=hx('#E0ECE9'), lane=0.93,
        lumps=[(0.12,0.06,0.15,0.13,2.0),(0.33,0.075,0.12,0.15,2.1),(0.55,0.06,0.14,0.12,2.0),
               (0.75,0.07,0.15,0.14,2.0),(0.96,0.06,0.12,0.13,2.0)]),
]

img=Image.new('RGB',(W,H))
stops=[(0.0,hx('#F4F5F1')),(0.42,hx('#E9F0EC')),(0.66,hx('#DAE7E3')),(1.0,hx('#D3E3E0'))]
for y in range(H):
    t=y/(H-1)
    for i in range(len(stops)-1):
        if stops[i][0]<=t<=stops[i+1][0]:
            u=(t-stops[i][0])/(stops[i+1][0]-stops[i][0]); c=lerp(stops[i][1],stops[i+1][1],u); break
    for x in range(W): img.putpixel((x,y),tuple(int(v) for v in c))

# sun
arr=np.array(img,dtype=np.float32); yy,xx=np.mgrid[0:H,0:W]
sx,sy=0.275*W,0.235*H
d=np.sqrt(((xx-sx)/(H*0.26))**2+((yy-sy)/(H*0.26))**2)
halo=np.exp(-(d*1.2)**2)*0.62; core=np.exp(-(d*3.3)**2)
arr=arr*(1-halo[...,None]*0.8)+np.array(hx('#EFD9BF'),dtype=np.float32)*(halo[...,None]*0.8)
arr=arr*(1-core[...,None])+np.array(hx('#F9E6CC'),dtype=np.float32)*core[...,None]
img=Image.fromarray(np.clip(arr,0,255).astype('uint8'))

def rasterize(img, ys_func, top_col, bot_col, base, falloff, y_ref, x0=-0.15, x1=1.15, steps=800, ribbon=None):
    arr=np.array(img,dtype=np.float32); W_,H_=img.size
    tops=np.ones(W_)*H_*3
    prev=None
    for i in range(steps+1):
        x=x0+(x1-x0)*i/steps; yf=ys_func(x)
        px=(x-x0)/(x1-x0)*W_
        if prev is not None:
            px0,py0=prev; px1,py1=px,yf*H_
            if px1>px0:
                for p in range(max(0,int(round(px0))),min(W_,int(round(px1)))):
                    t=(p-px0)/max(1e-6,px1-px0); ty=py0+(py1-py0)*t
                    if ty<tops[p]: tops[p]=ty
        prev=(px,yf*H_)
    ys=np.arange(H_)[:,None]; mask=ys>=tops[None,:]
    if ribbon:
        # vertical gradient by local v stored via y_ref/base
        pass
    v=np.clip((base-ys/H_)/max(1e-4,(base-y_ref)),0,1)
    t=np.exp(-abs(falloff)*v)
    top=np.array(top_col,dtype=np.float32)[None,None,:]; bot=np.array(bot_col,dtype=np.float32)[None,None,:]
    col=top+(bot-top)*t[...,None]
    arr[:,:,:3]=np.where(mask[...,None],col,arr[:,:,:3])
    return Image.fromarray(np.clip(arr,0,255).astype('uint8'))

def render_cloud(img, spec):
    # soft cloud bank: lumpy silhouette filled with vertical gradient + slight blur
    arr=np.array(img,dtype=np.float32); W_,H_=img.size
    # mask via per-column top
    mask=np.zeros((H_,W_),dtype=np.float32)
    tops=np.ones(W_)*H_*2
    ymin=min(cloud_profile(x,spec,3.0+spec['level']*9) for x in [i/600*1.3-0.15 for i in range(601)])
    for px in range(W_):
        x=(px/W_)*(1.3)-0.15
        tops[px]=cloud_profile(x,spec,3.0+spec['level']*9)*H_
    ys=np.arange(H_)[:,None]
    m=(ys>=tops[None,:]).astype(np.float32)
    # fade alpha to 0 at bottom over some height
    alpha=m*0.92
    # vertical gradient: top color near silhouette, bottom color deeper
    yf=ys/H_
    t=np.clip((yf-tops[None,:]/H_)/0.11,0,1)
    top=np.array(spec['color_top'],dtype=np.float32)[None,None,:]
    bot=np.array(spec['color_bot'],dtype=np.float32)[None,None,:]
    col=top*(1-t[...,None])+bot*t[...,None]
    # blur mask a bit for softness
    mimg=Image.fromarray((alpha*255).astype('uint8')).filter(ImageFilter.GaussianBlur(H*spec['blur']))
    a=(np.array(mimg,dtype=np.float32)/255.0)[...,None]
    arr[:,:,:3]=arr[:,:,:3]*(1-a)+col*a
    return Image.fromarray(np.clip(arr,0,255).astype('uint8'))

for idx,L in enumerate(LAYERS):
    ys=lambda x,L=L,idx=idx: layer_profile(x,L,1.3+idx*2.1)
    y_ref=min(ys(i/600*1.3-0.15) for i in range(601))
    img=rasterize(img, ys, L['top'], L['bottom'], L['base'], L['falloff'], y_ref)
    for C in CLOUDS:
        if C['after']==idx:
            img=render_cloud(img, C)
img.save(r'C:/Works/GitHubProjects/HundunWorld/Temp/mock_login_bg.png')
print('saved')
