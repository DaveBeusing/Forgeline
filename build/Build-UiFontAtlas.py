"""Build the bundled UI distance-field atlas; never invoked by a player."""
import io
import argparse, gzip, hashlib, json, unicodedata
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont, __version__ as pillow_version
from fontTools.ttLib import TTFont
from scipy.ndimage import distance_transform_edt

ROOT = Path(__file__).resolve().parents[1]
FONTS = ROOT / 'assets/source/ui/fonts'
SIZE, SPREAD, WIDTH, HEIGHT = 48, 6, 2048, 2560
# Outlines are rasterized above atlas resolution, then the exact distance is sampled at texel centers.
OVERSAMPLE = 8
# Pairs outside this range are rare in interface text and would only enlarge the metrics.
KERNED = set(range(33,127)) | set(range(192,256)) | {0x2013,0x2014,0x2018,0x2019,0x201c,0x201d,0x2026}
CODEPOINTS = sorted(set(range(32,127)) | set(range(160,384)) | set(range(0x370,0x500)) | set(map(ord,'\u2013\u2014\u2018\u2019\u201c\u201d\u2022\u2026\u2190\u2191\u2192\u2193\u21b5\u2713\ufffd')))

# Each face lists its files by priority. B612 has the Western European letters, Inter adds the remaining ones for names.
FACES = (('B612-Regular.ttf','Inter-Medium.ttf'),('B612-Bold.ttf','Inter-Bold.ttf'),('B612Mono-Regular.ttf',))

def tabular_figures(tt):
    """Digits use one common advance, so live quantities do not shift while they change."""
    if 'GSUB' not in tt: return {}
    table = tt['GSUB'].table
    lookups = {i for r in table.FeatureList.FeatureRecord if r.FeatureTag == 'tnum' for i in r.Feature.LookupListIndex}
    mapping = {}
    for index in sorted(lookups):
        for sub in table.LookupList.Lookup[index].SubTable:
            mapping.update(getattr(getattr(sub, 'ExtSubTable', sub), 'mapping', {}))
    return mapping

def pair_adjustments(tt, ids):
    """Read horizontal pair kerning from the font's GPOS table."""
    if 'GPOS' not in tt: return {}
    table = tt['GPOS'].table
    lookups = {i for r in table.FeatureList.FeatureRecord if r.FeatureTag == 'kern' for i in r.Feature.LookupListIndex}
    pairs = {}
    for index in sorted(lookups):
        found = {}
        for sub in table.LookupList.Lookup[index].SubTable:
            sub = getattr(sub, 'ExtSubTable', sub)
            if sub.LookupType != 2: continue
            covered = [g for g in sub.Coverage.glyphs if g in ids]
            if sub.Format == 1:
                for glyph in covered:
                    for record in sub.PairSet[sub.Coverage.glyphs.index(glyph)].PairValueRecord:
                        if record.SecondGlyph in ids:
                            found.setdefault((glyph, record.SecondGlyph), getattr(record.Value1, 'XAdvance', 0) if record.Value1 else 0)
            else:
                for glyph in covered:
                    row = sub.Class1Record[sub.ClassDef1.classDefs.get(glyph, 0)].Class2Record
                    for second in ids:
                        value = row[sub.ClassDef2.classDefs.get(second, 0)].Value1
                        found.setdefault((glyph, second), getattr(value, 'XAdvance', 0) if value else 0)
        for pair, value in found.items(): pairs[pair] = pairs.get(pair, 0) + value
    return {(ids[a], ids[b]): value for (a, b), value in pairs.items() if value}

def build():
    atlas = np.zeros((HEIGHT, WIDTH), dtype=np.uint8)
    glyphs, kern, files = [], [], []
    x = y = row_height = 0
    for face, names in enumerate(FACES):
        fonts = []
        for name in names:
            path = FONTS / name
            tt = TTFont(path)
            fonts.append((tt, tt.getBestCmap(), tabular_figures(tt), {}, ImageFont.truetype(str(path), SIZE * OVERSAMPLE, layout_engine=ImageFont.Layout.RAQM)))
            if all(entry['file'] != name for entry in files):
                files.append(dict(file=name,sha256=hashlib.sha256(path.read_bytes()).hexdigest(),version=tt['name'].getDebugName(5)))
        for cp in CODEPOINTS:
            replacement = cp == 0xfffd
            # The visible marker for unknown characters is the question mark of the first font inside a drawn frame.
            source = fonts[0] if replacement else next((font for font in fonts if cp in font[1]), None)
            if source is None: continue
            tt, cmap, figures, ids, fine = source
            upem = tt['head'].unitsPerEm
            character = '?' if replacement else chr(cp)
            digit = 48 <= cp <= 57
            features = ['tnum'] if digit and figures else []
            glyph_name = figures.get(cmap[cp], cmap[cp]) if digit else cmap[ord(character)]
            fine_box = fine.getbbox(character, anchor='ls', features=features)
            left, top = (int(np.floor(v / OVERSAMPLE)) for v in fine_box[:2])
            right, bottom = (int(np.ceil(v / OVERSAMPLE)) for v in fine_box[2:])
            advance = tt['hmtx'][glyph_name][0] * SIZE / upem
            if replacement: left,top,right,bottom,advance = left-6,top-5,right+6,bottom+5,advance+12
            if cp in KERNED and not digit and not replacement: ids[cmap[cp]] = cp
            if right == left or bottom == top or character.isspace():
                glyphs.append(dict(face=face,codepoint=cp,x=0,y=0,width=0,height=0,left=0,top=0,advance=round(advance,6)))
                continue
            w,h = right-left+2*SPREAD,bottom-top+2*SPREAD
            if x+w > WIDTH: x=0; y+=row_height+2; row_height=0
            if y+h > HEIGHT: raise RuntimeError('Atlas capacity exceeded')
            image=Image.new('L',(w*OVERSAMPLE,h*OVERSAMPLE))
            draw=ImageDraw.Draw(image)
            draw.text(((SPREAD-left)*OVERSAMPLE,(SPREAD-top)*OVERSAMPLE),character,font=fine,fill=255,anchor='ls',features=features)
            if replacement:
                edge=SPREAD*OVERSAMPLE
                draw.rectangle((edge,edge,image.width-edge-1,image.height-edge-1),outline=255,width=3*OVERSAMPLE)
                left+=6
            mask=np.asarray(image)>=128
            field=(distance_transform_edt(mask)-distance_transform_edt(~mask))/OVERSAMPLE
            middle=OVERSAMPLE//2
            distance=(field[middle-1::OVERSAMPLE,middle-1::OVERSAMPLE]+field[middle::OVERSAMPLE,middle::OVERSAMPLE])/2
            field=np.clip(np.rint(128+distance*127/SPREAD),0,255).astype(np.uint8)
            atlas[y:y+h,x:x+w]=field
            glyphs.append(dict(face=face,codepoint=cp,x=x,y=y,width=w,height=h,left=left-SPREAD,top=top-SPREAD,advance=round(advance,6)))
            x+=w+2; row_height=max(row_height,h)
        for tt, _, _, ids, _ in fonts:
            upem = tt['head'].unitsPerEm
            for (a,b),value in sorted(pair_adjustments(tt, ids).items()):
                kern.append(dict(face=face,left=a,right=b,adjustment=round(value*SIZE/upem,6)))
            tt.close()
    alpha=atlas.tobytes()
    metadata=dict(version=1,resourceId='font.ui.interface',width=WIDTH,height=HEIGHT,pixelSize=SIZE,spread=SPREAD,
                  ascent=44.554688,lineHeight=55.875,alphaSha256=hashlib.sha256(alpha).hexdigest(),
                  compositions=[dict(base=ord(parts[0]),mark=ord(parts[1]),composed=cp) for cp in CODEPOINTS if len(parts:=unicodedata.normalize("NFD",chr(cp)))==2],sourceRevision='googlefonts/b612@48ac6ba6, inter-ui@4.1.1',pillow=pillow_version,sources=files,glyphs=glyphs,kerning=kern)
    rgba=np.full((HEIGHT,WIDTH,4),255,dtype=np.uint8);rgba[:,:,3]=atlas
    return alpha, metadata, Image.fromarray(rgba)

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--verify',action='store_true');args=parser.parse_args()
    alpha, metadata, image=build()
    png=io.BytesIO(); image.save(png,format='PNG',optimize=False,compress_level=9)
    metadata['pngSha256']=hashlib.sha256(png.getvalue()).hexdigest()
    encoded=(json.dumps(metadata,ensure_ascii=False,sort_keys=True,separators=(',',':'))+'\n').encode('utf-8')
    compressed=gzip.compress(alpha,compresslevel=9,mtime=0)
    if args.verify:
        assert (FONTS/'atlas.alpha.gz').read_bytes()==compressed,'Atlas differs'
        assert (FONTS/'metrics.json').read_bytes()==encoded,'Metrics differ'
        assert (FONTS/'atlas.png').read_bytes()==png.getvalue(),'PNG differs'
    else:
        (FONTS/'atlas.alpha.gz').write_bytes(compressed);(FONTS/'metrics.json').write_bytes(encoded)
        (FONTS/'atlas.png').write_bytes(png.getvalue())
    print(f'{len(metadata["glyphs"])} glyphs, {len(metadata["kerning"])} kerning pairs; {len(compressed)} compressed bytes')
if __name__=='__main__': main()
