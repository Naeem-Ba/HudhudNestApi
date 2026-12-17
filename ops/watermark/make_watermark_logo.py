from PIL import Image, ImageFilter, ImageChops, ImageDraw
import numpy as np, sys
src = Image.open(sys.argv[1] if len(sys.argv) > 1 else "horizontal-logo.png").convert('RGBA')
bb = src.getchannel('A').getbbox(); src = src.crop(bb)       # tight crop, official artwork untouched on disk
W,H = src.size
alpha = src.getchannel('A')
def white_with_edge(alpha, edge_px, shadow_blur, shadow_op):
    pad = 40
    A = Image.new('L',(alpha.width+2*pad, alpha.height+2*pad),0); A.paste(alpha,(pad,pad))
    # outline: dilate alpha
    outline = A.filter(ImageFilter.MaxFilter(2*edge_px+1))
    shadow = outline.filter(ImageFilter.GaussianBlur(shadow_blur))
    out = Image.new('RGBA', A.size, (0,0,0,0))
    sh = Image.new('RGBA', A.size, (0,0,0,0)); sh.putalpha(shadow.point(lambda v:int(v*shadow_op)))
    ol = Image.new('RGBA', A.size, (20,20,20,0)); ol.putalpha(outline.point(lambda v:int(v*0.85)))
    fg = Image.new('RGBA', A.size, (255,255,255,0)); fg.putalpha(A)
    out = Image.alpha_composite(out, sh); out = Image.alpha_composite(out, ol); out = Image.alpha_composite(out, fg)
    return out.crop(out.getbbox())
v1 = white_with_edge(alpha, 15, 26, 0.95)
v1.save(sys.argv[2] if len(sys.argv) > 2 else 'watermark-logo-v1.png'); print('wm', v1.size)
