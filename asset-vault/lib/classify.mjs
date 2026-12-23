export const CATEGORIES = {
  'model3d': { label: '3D 模型', color: '#ff8a5c', icon: 'cube', engine: true },
  'static-mesh': { label: '静态网格体', color: '#ffb454', icon: 'mesh', engine: true },
  'skeletal-animation': { label: '骨骼动画', color: '#a78bfa', icon: 'motion', engine: true },
  'material': { label: '材质', color: '#4ade80', icon: 'sphere', engine: true },
  'texture': { label: '贴图', color: '#38bdf8', icon: 'image', engine: true },
  'particle': { label: '粒子特效', color: '#f472b6', icon: 'sparkles', engine: true },
  'prefab': { label: '预制体', color: '#facc15', icon: 'blocks', engine: true },
  'scene': { label: '场景', color: '#2dd4bf', icon: 'map', engine: true },
  'audio': { label: '音频', color: '#c084fc', icon: 'audio', engine: true },
  'font': { label: '字体', color: '#a3e635', icon: 'type', engine: true },
  'design-doc': { label: '设计方案', color: '#fb7185', icon: 'book', engine: false },
  'tech-doc': { label: '技术文档', color: '#93c5fd', icon: 'doc', engine: false },
  'data': { label: '数据配置', color: '#94a3b8', icon: 'braces', engine: false },
  'other': { label: '其他资产', color: '#8b95a5', icon: 'file', engine: false }
};

export const CATEGORY_ORDER = Object.keys(CATEGORIES);

const FLAX_CLASS_MAP = {
  SkinnedModel: 'model3d',
  StaticModel: 'static-mesh',
  Model: 'static-mesh',
  Mesh: 'static-mesh',
  Animation: 'skeletal-animation',
  AnimationGraph: 'skeletal-animation',
  SceneAnimation: 'skeletal-animation',
  Skeleton: 'skeletal-animation',
  SkinnedAnimation: 'skeletal-animation',
  Material: 'material',
  MaterialInstance: 'material',
  MaterialBase: 'material',
  Texture: 'texture',
  Texture2D: 'texture',
  CubeTexture: 'texture',
  RenderTarget: 'texture',
  ParticleSystem: 'particle',
  ParticleEmitter: 'particle',
  ParticleEffect: 'particle',
  Prefab: 'prefab',
  Scene: 'scene',
  AudioClip: 'audio',
  Audio: 'audio',
  FontAsset: 'font',
  Font: 'font',
  RawDataAsset: 'data',
  JsonAsset: 'data'
};

const EXT_CATEGORY = {
  '.fbx': 'model3d', '.obj': 'model3d', '.glb': 'model3d', '.gltf': 'model3d', '.dae': 'model3d',
  '.usd': 'model3d', '.usdz': 'model3d', '.abc': 'model3d', '.blend': 'model3d', '.max': 'model3d',
  '.ma': 'model3d', '.mb': 'model3d', '.3ds': 'model3d',
  '.png': 'texture', '.jpg': 'texture', '.jpeg': 'texture', '.tga': 'texture', '.dds': 'texture',
  '.bmp': 'texture', '.webp': 'texture', '.exr': 'texture', '.hdr': 'texture', '.tif': 'texture',
  '.tiff': 'texture', '.psd': 'texture', '.gif': 'texture', '.ktx2': 'texture', '.svg': 'texture',
  '.mat': 'material', '.material': 'material',
  '.anim': 'skeletal-animation', '.bvh': 'skeletal-animation',
  '.vfx': 'particle', '.particle': 'particle', '.pfx': 'particle', '.spritz': 'particle', '.niagara': 'particle',
  '.prefab': 'prefab',
  '.scene': 'scene', '.umap': 'scene', '.level': 'scene',
  '.wav': 'audio', '.mp3': 'audio', '.ogg': 'audio', '.flac': 'audio', '.aiff': 'audio',
  '.ttf': 'font', '.otf': 'font', '.woff': 'font', '.woff2': 'font',
  '.pcgspec': 'data', '.pcgscene': 'data', '.json': 'data', '.jsonc': 'data', '.yaml': 'data',
  '.yml': 'data', '.xml': 'data', '.csv': 'data', '.ini': 'data', '.cfg': 'data', '.toml': 'data',
  '.bin': 'data'
};

const DOC_EXTS = new Set(['.md', '.mdx', '.txt', '.doc', '.docx', '.pdf', '.rtf', '.adoc']);
const DESIGN_DOC_RE = /(设计|方案|策划|概念|玩法|世界观|剧情|美术|愿景|规范|规则|gdd|design|plan|concept|world[\s_-]?setting|worldsetting|proposal|redesign|designdoc|pitch|roadmap|vision)/i;

export function classify(ext, relPath, meta = {}) {
  const p = String(relPath || '').replace(/\\/g, '/');
  const lower = p.toLowerCase();

  if (ext === '.flax' && meta.typeName) {
    const cat = FLAX_CLASS_MAP[meta.typeName];
    // GASP 目录下的 RawDataAsset 实为动画烘焙数据
    if ((cat === 'data' || !cat) && /(^|\/)gasp\//i.test(p)) {
      return { category: 'skeletal-animation', subType: 'GASP 动画烘焙数据' };
    }
    if (cat) return { category: cat, subType: meta.className || meta.typeName };
    return { category: 'other', subType: meta.className || meta.typeName };
  }

  // GASP 运行时动画数据：虽为 .bin/.json，本质是骨骼动画烘焙数据
  if (/(^|\/)gasp\//i.test(p) && (ext === '.bin' || ext === '.json')) {
    return { category: 'skeletal-animation', subType: ext === '.bin' ? 'GASP 动画烘焙数据' : 'GASP 动画清单' };
  }

  if (DOC_EXTS.has(ext)) {
    const category = DESIGN_DOC_RE.test(p) ? 'design-doc' : 'tech-doc';
    return { category, subType: ext === '.md' || ext === '.mdx' ? 'Markdown' : ext.slice(1).toUpperCase() + ' 文档' };
  }

  const cat = EXT_CATEGORY[ext];
  if (cat) {
    let subType = ext.slice(1).toUpperCase();
    if (ext === '.prefab') subType = 'Prefab';
    if (ext === '.scene') subType = 'Scene';
    return { category: cat, subType };
  }

  // 目录启发式：粒子/特效、动画、贴图等目录下的未知扩展名
  if (/(particle|vfx|niagara|特效)/i.test(lower)) return { category: 'particle', subType: ext.slice(1).toUpperCase() || '文件' };
  if (/(animation|anim|gasp)/i.test(lower)) return { category: 'skeletal-animation', subType: ext.slice(1).toUpperCase() || '文件' };
  if (/(texture|tex)/i.test(lower) && ['.tga', '.dds'].includes(ext)) return { category: 'texture', subType: ext.slice(1).toUpperCase() };
  return { category: 'other', subType: ext ? ext.slice(1).toUpperCase() : '无扩展名' };
}

export function categoryInfo(cat) {
  return CATEGORIES[cat] || CATEGORIES.other;
}
