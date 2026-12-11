# Writes a very-low-graphics, muted copy of Two Point Museum's localpreferences.json (MessagePack, see mp.py): the template that
# set-low-prefs.ps1 / run-autotest.ps1 copy into each test copy's own LocalLow folder. Reads a preferences file, never writes it.
# usage: python -I make-low-prefs.py <dir of mp.py> <in localpreferences.json> <out file>
# Values checked in the game's Video tab on the PC: Windowed, Very Low preset, VSync off, Framerate Limit 30.
import sys
sys.path.insert(0, sys.argv[1])
from mp import load, enc, F32

if sys.argv[2] == sys.argv[3]:
    sys.exit('refusing to overwrite the input file')
b, objs = load(sys.argv[2])
root = objs[0][2]
v = root['_videoPreferences'][2]
v['_lastSelectedQualityLevel'] = 0
v['_framerateLimit'] = 30
v['_VSyncMode'] = 0
q = v['_qualityPreferences'][2]
q.update({
    'ShadowQuality': 0, 'CharacterShadowQuality': 0, 'TextureQuality': 0,
    'PostProcessingQuality': 0, 'AmbientOcclusionMode': 0, 'AmbientOcclusionQualityMode': 0,
    'AntiAliasing': 0, 'AntiAliasingQuality': 0, 'AnimationSkinningQualityMode': 0,
    'ReflectionsQualityMode': 0, 'LightingQualityMode': 0, 'RenderScale': F32(0.5),
    'MSAACount': 1, 'Bloom': False, 'AnisoFiltering': False, 'DepthOfField': False,
    'CharacterCullBias': F32(0.5), 'GlobalLODBias': F32(0.3),
})
root['_audioPreferences'][2]['_muted'] = True
open(sys.argv[3], 'wb').write(b''.join(enc(o) for o in objs))
print('wrote', sys.argv[3])
