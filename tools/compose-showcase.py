import sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont
src, out, assets = sys.argv[1], sys.argv[2], sys.argv[3]
WORK=(242,243,245); TEXT=(26,26,28); SUB=(107,114,128); ACC=(47,98,240)
F="/usr/share/fonts/opentype/inter/"
def font(w, s): return ImageFont.truetype(F+{"b":"Inter-Bold.otf","sb":"Inter-SemiBold.otf","r":"Inter-Regular.otf","m":"Inter-Medium.otf"}[w], s)

def shadowed(img, radius=0, blur=18, offset=(0,8), alpha=60, pad=40):
    w,h=img.size
    canvas=Image.new("RGBA",(w+pad*2,h+pad*2),(0,0,0,0))
    sh=Image.new("RGBA",canvas.size,(0,0,0,0)); d=ImageDraw.Draw(sh)
    d.rounded_rectangle([pad+offset[0],pad+offset[1],pad+w+offset[0],pad+h+offset[1]],radius,fill=(0,0,0,alpha))
    sh=sh.filter(ImageFilter.GaussianBlur(blur)); canvas.alpha_composite(sh)
    mask=Image.new("L",img.size,0); ImageDraw.Draw(mask).rounded_rectangle([0,0,w-1,h-1],radius,fill=255)
    canvas.paste(img.convert("RGBA"),(pad,pad),mask)
    return canvas

def on_workspace(img, margin=48, radius=6):
    s=shadowed(img, radius=radius)
    bg=Image.new("RGBA",(s.width+margin*2-80, s.height+margin*2-80),WORK+(255,))
    bg.alpha_composite(s,(margin-40,margin-40))
    return bg

def round_corners(img, r):
    mask=Image.new("L",img.size,0); ImageDraw.Draw(mask).rounded_rectangle([0,0,img.width-1,img.height-1],r,fill=255)
    o=Image.new("RGBA",img.size,(0,0,0,0)); o.paste(img.convert("RGBA"),(0,0),mask); return o

hero=Image.open(f"{src}/hero.png").convert("RGB")
hero_top=hero.crop((0,0,hero.width,int(hero.height*0.62)))

# 1. Banner
W,H=1600,560
b=Image.new("RGBA",(W,H),WORK+(255,)); d=ImageDraw.Draw(b)
icon=Image.open(f"{assets}/NativeWrite.png").convert("RGBA").resize((112,112),Image.LANCZOS)
b.alpha_composite(icon,(96,120))
d.text((96,262),"NativeWrite",font=font("b",76),fill=TEXT)
d.text((100,356),"Natural handwriting for Windows.",font=font("m",30),fill=TEXT)
d.text((100,398),"Surface · pen tablets · classroom smartboards",font=font("r",24),fill=SUB)
x=100
for chip in ["WinUI 3","Win2D GPU ink","x64 + ARM64","Offline · local-first"]:
    tw=d.textlength(chip,font=font("m",18)); d.rounded_rectangle([x,452,x+tw+28,488],18,fill=(255,255,255),outline=(225,227,232))
    d.text((x+14,460),chip,font=font("m",18),fill=TEXT); x+=tw+40
page=hero_top.resize((int(hero_top.width*0.62),int(hero_top.height*0.62)),Image.LANCZOS)
card=shadowed(page,radius=8,blur=22,alpha=70)
b.alpha_composite(card,(W-card.width-40,H-card.height+150))
b=round_corners(b,28); b.save(f"{out}/banner.png")

# 2. Pages on the workspace
on_workspace(hero_top.resize((1000,int(hero_top.height*1000/hero_top.width)),Image.LANCZOS)).save(f"{out}/notes.png")
sb=Image.open(f"{src}/smartboard.png").convert("RGB"); sb=sb.resize((1200,int(sb.height*1200/sb.width)),Image.LANCZOS)
on_workspace(sb).save(f"{out}/smartboard.png")
pens=Image.open(f"{src}/pens.png").convert("RGB")
on_workspace(pens.resize((900,int(pens.height*900/pens.width)),Image.LANCZOS),radius=18).save(f"{out}/pens.png")

# 3. Paper colours 2x2
names=["paper-white","paper-cream","paper-blue","paper-black"]; labels=["White · small squares","Cream · lined","Pale blue · dotted","Black · small squares"]
tiles=[Image.open(f"{src}/{n}.png").convert("RGB") for n in names]
tw_=520; tiles=[t.resize((tw_,int(t.height*tw_/t.width)),Image.LANCZOS) for t in tiles]; th=tiles[0].height
g=Image.new("RGBA",(tw_*2+3*56, (th+44)*2+3*40),WORK+(255,)); dg=ImageDraw.Draw(g)
for i,(t,l) in enumerate(zip(tiles,labels)):
    cx=56+(i%2)*(tw_+56); cy=40+(i//2)*(th+44+40)
    g.alpha_composite(shadowed(t,radius=6,pad=30),(cx-30,cy-30))
    dg.text((cx+2,cy+th+12),l,font=font("m",20),fill=SUB)
g.save(f"{out}/papers.png")

# 4. Template gallery
names=[l.strip() for l in open(f"{src}/templates.txt")]
thumbs=[Image.open(f"{src}/tpl-{i+1:02d}.png").convert("RGB") for i in range(len(names))]
cols=6; tw_=190; th=int(tw_*297/210); gx=34; gy=70
rows=(len(thumbs)+cols-1)//cols
gal=Image.new("RGBA",(cols*tw_+(cols+1)*gx, rows*(th+gy)+gx),WORK+(255,)); dg=ImageDraw.Draw(gal)
for i,(t,n) in enumerate(zip(thumbs,names)):
    cx=gx+(i%cols)*(tw_+gx); cy=gx+(i//cols)*(th+gy)
    t=t.resize((tw_,th),Image.LANCZOS)
    gal.alpha_composite(shadowed(t,radius=4,blur=10,alpha=45,pad=20,offset=(0,4)),(cx-20,cy-20))
    w=dg.textlength(n,font=font("m",16)); dg.text((cx+(tw_-w)/2,cy+th+14),n,font=font("m",16),fill=SUB)
gal.save(f"{out}/templates.png")
print("composed")
