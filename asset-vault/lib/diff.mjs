/**
 * 行级差异：先裁剪公共前后缀，剩余部分用 LCS 动态规划；超大块退化为整块替换。
 * 返回 [{t:'eq'|'add'|'del', text, a, b}]，a/b 为 1 起始行号（缺省为 null）。
 */
export function diffLines(oldText, newText) {
  const a = String(oldText ?? '').replace(/\r\n?/g, '\n').split('\n');
  const b = String(newText ?? '').replace(/\r\n?/g, '\n').split('\n');

  let start = 0;
  while (start < a.length && start < b.length && a[start] === b[start]) start++;
  let endA = a.length - 1;
  let endB = b.length - 1;
  while (endA >= start && endB >= start && a[endA] === b[endB]) { endA--; endB--; }

  const rows = [];
  for (let k = 0; k < start; k++) rows.push({ t: 'eq', text: a[k], a: k + 1, b: k + 1 });

  const midA = a.slice(start, endA + 1);
  const midB = b.slice(start, endB + 1);
  const n = midA.length;
  const m = midB.length;

  if (n && m && n * m <= 3_000_000) {
    // dp[i][j] = LCS 长度
    const dp = new Uint16Array((n + 1) * (m + 1));
    const w = m + 1;
    for (let i = n - 1; i >= 0; i--) {
      for (let j = m - 1; j >= 0; j--) {
        dp[i * w + j] = midA[i] === midB[j]
          ? dp[(i + 1) * w + j + 1] + 1
          : Math.max(dp[(i + 1) * w + j], dp[i * w + j + 1]);
      }
    }
    let i = 0, j = 0;
    while (i < n && j < m) {
      if (midA[i] === midB[j]) {
        rows.push({ t: 'eq', text: midA[i], a: start + i + 1, b: start + j + 1 });
        i++; j++;
      } else if (dp[(i + 1) * w + j] >= dp[i * w + j + 1]) {
        rows.push({ t: 'del', text: midA[i], a: start + i + 1, b: null });
        i++;
      } else {
        rows.push({ t: 'add', text: midB[j], a: null, b: start + j + 1 });
        j++;
      }
    }
    while (i < n) { rows.push({ t: 'del', text: midA[i], a: start + i + 1, b: null }); i++; }
    while (j < m) { rows.push({ t: 'add', text: midB[j], a: null, b: start + j + 1 }); j++; }
  } else {
    for (let i = 0; i < n; i++) rows.push({ t: 'del', text: midA[i], a: start + i + 1, b: null });
    for (let j = 0; j < m; j++) rows.push({ t: 'add', text: midB[j], a: null, b: start + j + 1 });
  }

  const tailStart = endA + 1;
  for (let k = 0; k < a.length - tailStart; k++) {
    rows.push({ t: 'eq', text: a[tailStart + k], a: tailStart + k + 1, b: (endB + 1) + k + 1 });
  }

  const added = rows.filter((r) => r.t === 'add').length;
  const removed = rows.filter((r) => r.t === 'del').length;
  return { rows, added, removed };
}
