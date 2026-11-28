const svgModules = import.meta.glob('../*.svg', {
  eager: true,
  query: '?url',
  import: 'default',
})

export const groups = [
  { id: 'foundation', name: '设计系统', range: 'FOUNDATION', description: '色彩、字体、标签与组件规范' },
  { id: 'core', name: '核心流程', range: 'A — F', description: '主菜单、战斗与四季世界' },
  { id: 'gameplay', name: '核心玩法', range: 'G — P', description: '行囊、任务、剧情与社交入口' },
  { id: 'growth', name: '养成探索', range: 'Q — Z', description: '地图、锻造、宗门与生活玩法' },
  { id: 'events', name: '进阶活动', range: 'AA — AH', description: '突破、竞技、战令与交易' },
  { id: 'social', name: '社交生活', range: 'AI — AM', description: '帮派、灵兽、情缘与外观' },
  { id: 'experience', name: '引导体验', range: 'AN — AW', description: '新手、设置、辅助与沉浸体验' },
  { id: 'components', name: '行囊弹窗', range: 'BA — BB', description: '极简行囊与物品镶嵌' },
]

const codeOrder = Object.fromEntries(
  Array.from({ length: 26 }, (_, index) => [String.fromCharCode(65 + index), index + 1]),
)

function codeRank(code) {
  return [...code].reduce((rank, letter) => rank * 26 + codeOrder[letter], 0)
}

function getGroup(code) {
  if (!code) return 'foundation'
  const rank = codeRank(code)
  if (rank <= codeRank('F')) return 'core'
  if (rank <= codeRank('P')) return 'gameplay'
  if (rank <= codeRank('Z')) return 'growth'
  if (rank <= codeRank('AH')) return 'events'
  if (rank <= codeRank('AM')) return 'social'
  if (rank <= codeRank('AW')) return 'experience'
  return 'components'
}

function getCode(fileName) {
  const match = fileName.match(/^界面稿([A-Z]+)-/)
  return match ? match[1] : null
}

function getTitle(fileName) {
  const withoutExtension = fileName.replace(/\.svg$/, '')
  const match = withoutExtension.match(/^界面稿([A-Z]+)-(.+?)（横屏）$/)
  return match ? match[2] : withoutExtension
}

export const pages = Object.entries(svgModules)
  .map(([path, url]) => {
    const fileName = decodeURIComponent(path.split('/').pop())
    const code = getCode(fileName)
    return {
      id: code || fileName.replace(/\.svg$/, ''),
      code,
      title: getTitle(fileName),
      fileName,
      url,
      group: getGroup(code),
      ratio: fileName.includes('说明标签') ? '32 / 1' : fileName === '物品详情面板.svg' ? '542 / 437' : '16 / 9',
    }
  })
  .sort((a, b) => {
    if (a.id === '设计系统总览') return -1
    if (b.id === '设计系统总览') return 1
    if (a.code && b.code) return a.code.length - b.code.length || a.code.localeCompare(b.code)
    if (a.code) return -1
    if (b.code) return 1
    return a.fileName.localeCompare(b.fileName, 'zh-CN')
  })

export function getPageIndex(id) {
  return pages.findIndex((page) => page.id === id)
}
