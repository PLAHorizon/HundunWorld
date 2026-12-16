/* 天机赐名：与游戏 C# ChineseNaming 同源数据的 Web 交互实现。 */
(function () {
  'use strict';

  const data = window.HundunNameData;
  if (!data) {
    console.error('天机赐名字库未加载');
    return;
  }

  const $ = id => document.getElementById(id);
  const input = $('nameInput');
  const count = $('count');
  const hint = $('hint');
  const goBtn = $('go');
  const candidatesBox = $('candidates');
  const meaning = $('fateMeaning');
  const source = $('fateSource');
  const meta = $('fateMeta');
  const diceBtn = $('dice');
  const refreshBtn = $('refreshNames');
  const DEFAULT_HINT = '汉字二至六字；亦兼容字母与数字，最终名以服务器创建结果为准';
  const COMMON = new Set(Array.from(data.common));
  const surnameMap = new Map(data.surnames.map(s => [s.text, s]));
  const state = { style: 0, length: 0, candidates: [], selected: -1, validation: null };

  function isHan(ch) {
    const code = ch.charCodeAt(0);
    return code >= 0x4e00 && code <= 0x9fa5;
  }

  function validate(raw) {
    const normalized = (raw || '').trim();
    if (!normalized.length) return { isValid: false, normalized, message: '请先题名，或请天机赐名' };
    if (normalized.length < 2 || normalized.length > 6) {
      return { isValid: false, normalized, message: '姓名需为 2–6 个字符' };
    }

    let pureDigits = true;
    let outside = '';
    for (const ch of normalized) {
      const han = isHan(ch);
      const letter = /[A-Za-z]/.test(ch);
      const digit = /[0-9]/.test(ch);
      if (!han && !letter && !digit) {
        return { isValid: false, normalized, message: '姓名不能含空格或符号；请使用汉字、英文字母或数字' };
      }
      if (!digit) pureDigits = false;
      if (han && !COMMON.has(ch) && !outside) outside = ch;
    }
    if (pureDigits) return { isValid: false, normalized, message: '姓名不能为纯数字' };

    const lower = normalized.toLowerCase();
    if (data.unsuitableWords.some(w => lower.includes(w.toLowerCase())) || data.unsuitableFullNames.includes(normalized)) {
      return { isValid: false, normalized, message: '姓名含不适宜的字词，请另题一名' };
    }

    return {
      isValid: true,
      normalized,
      outside,
      message: outside
        ? `格式可用；「${outside}」不在 7000 通用字表中，请确认字形与生僻度`
        : '此名可用 · 尚未查重，最终以创建结果为准'
    };
  }

  function applyValidation(result) {
    state.validation = result;
    count.textContent = `${(input.value || '').length} / 6`;
    goBtn.disabled = !result.isValid;
    hint.textContent = result.message || DEFAULT_HINT;
    hint.style.color = !result.normalized ? '#7c7361'
      : !result.isValid ? '#a8443c'
      : result.outside ? '#8a6839' : '#5d7d63';
  }

  function currentGender() {
    return document.querySelector('#sex .sex__opt.on')?.dataset.sex === '女' ? 1 : 0;
  }

  function genderWeight(gender, requested) {
    if (gender === 2) return 3;
    return gender === requested ? 5 : 1;
  }

  function styleBit(style) {
    return style === 1 ? 2 : style === 2 ? 4 : 1;
  }

  function weightedPick(items, weight) {
    if (!items.length) return null;
    const weights = items.map(weight);
    const total = weights.reduce((a, b) => a + Math.max(1, b), 0);
    let roll = Math.random() * total;
    for (let i = 0; i < items.length; i++) {
      roll -= Math.max(1, weights[i]);
      if (roll < 0) return items[i];
    }
    return items[items.length - 1];
  }

  function pickSurname() {
    const total = data.surnames.reduce((sum, s) => sum + s.weight, 0);
    let roll = Math.random() * total;
    for (const surname of data.surnames) {
      roll -= surname.weight;
      if (roll < 0) return surname;
    }
    return data.surnames[0];
  }

  function joinPinyin(text) {
    return (text || '').split(/\s+/).filter(Boolean).join('');
  }

  function formatPinyin(surname, given) {
    const s = joinPinyin(surname?.pinyin || '');
    const g = joinPinyin(given);
    const cap = x => x ? x[0].toUpperCase() + x.slice(1) : '';
    return s ? `${cap(s)} · ${cap(g)}` : cap(g);
  }

  function makeCandidate(surname, given, pinyin, meaningText, source) {
    return {
      surname: surname.text,
      given,
      fullName: surname.text + given,
      pinyin: formatPinyin(surname, pinyin),
      meaning: meaningText,
      source
    };
  }

  function buildSingle(surname, bit, gender) {
    const pool = data.chars.filter(c => c.styles & bit);
    const c = weightedPick(pool, x => genderWeight(x.gender, gender));
    if (!c) return null;
    return makeCandidate(surname, c.text, c.pinyin, c.meaning, '单名 · 取一字之义');
  }

  function initial(pinyin) {
    const first = (pinyin || '').split(' ')[0].toLowerCase();
    if (/^(zh|ch|sh)/.test(first)) return first.slice(0, 2);
    return first.slice(0, 1);
  }

  function buildDouble(surname, bit, gender) {
    const phrases = data.phrases.filter(p => p.styles & bit);
    if (phrases.length && Math.random() < 0.7) {
      const p = weightedPick(phrases, x => genderWeight(x.gender, gender));
      if (p) return makeCandidate(surname, p.given, p.pinyin, p.meaning, p.source);
    }

    const pool = data.chars.filter(c => c.styles & bit);
    if (pool.length < 2) return null;
    let best = null;
    let bestScore = -Infinity;
    for (let i = 0; i < 18; i++) {
      const a = pool[Math.floor(Math.random() * pool.length)];
      const b = pool[Math.floor(Math.random() * pool.length)];
      if (a.text === b.text) continue;
      let score = Math.random() * 8;
      if (a.theme === b.theme) score += 4;
      if (a.gender === b.gender) score += 1.5;
      score += (genderWeight(a.gender, gender) + genderWeight(b.gender, gender)) * 0.7;
      if (initial(a.pinyin) !== initial(b.pinyin)) score += 0.8;
      if (score > bestScore) {
        bestScore = score;
        best = makeCandidate(surname, a.text + b.text, `${a.pinyin} ${b.pinyin}`, `${a.meaning}；${b.meaning}`, '合二字之义');
      }
    }
    return best;
  }

  function validGenerated(c) {
    if (!c || c.fullName.length < 2 || c.fullName.length > 6) return false;
    if (data.unsuitableFullNames.includes(c.fullName)) return false;
    if (data.unsuitableWords.some(w => c.fullName.includes(w))) return false;
    if ([...c.fullName].some(ch => !isHan(ch) || !COMMON.has(ch))) return false;
    if (c.given.includes(c.surname)) return false;
    if (new Set(c.fullName).size !== c.fullName.length) return false;
    return true;
  }

  function generateCandidates(showMessage) {
    const bit = styleBit(state.style);
    const gender = currentGender();
    const previous = new Set(state.candidates.map(c => c.fullName));
    const result = [];
    const usedGiven = new Set();

    for (let attempt = 0; attempt < 1200 && result.length < 3; attempt++) {
      const surname = pickSurname();
      const single = state.length === 1 || (state.length === 0 && Math.random() < 0.3);
      const candidate = single ? buildSingle(surname, bit, gender) : buildDouble(surname, bit, gender);
      if (!validGenerated(candidate)) continue;
      if (usedGiven.has(candidate.given) || previous.has(candidate.fullName) || result.some(c => c.fullName === candidate.fullName)) continue;
      usedGiven.add(candidate.given);
      result.push(candidate);
    }

    state.candidates = result;
    state.selected = -1;
    renderCandidates();
    meaning.textContent = '点击候选名落笔；也可直接在题名栏手写';
    source.textContent = '出处明确的标典源，其余为字义组合或人文意象，不冒用典故';
    if (showMessage && result.length) showToast('天机已赐三名，请择一落笔');
  }

  function renderCandidates() {
    candidatesBox.replaceChildren();
    state.candidates.forEach((c, index) => {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'candidate';
      button.title = `${c.meaning}\n${c.source}`;
      button.innerHTML = `<div class="candidate__name"></div><div class="candidate__pinyin"></div>`;
      button.querySelector('.candidate__name').textContent = c.fullName;
      button.querySelector('.candidate__pinyin').textContent = c.pinyin;
      button.addEventListener('click', () => selectCandidate(index));
      candidatesBox.appendChild(button);
    });
  }

  function selectCandidate(index) {
    const c = state.candidates[index];
    if (!c) return;
    state.selected = index;
    input.value = c.fullName;
    applyValidation(validate(input.value));
    meaning.textContent = c.meaning;
    source.textContent = c.source;
    candidatesBox.querySelectorAll('.candidate').forEach((el, i) => el.classList.toggle('on', i === index));
  }

  function onManualInput() {
    state.selected = -1;
    candidatesBox.querySelectorAll('.candidate').forEach(el => el.classList.remove('on'));
    applyValidation(validate(input.value));
    meaning.textContent = '手写题名 · 可继续修改，或点上方候选直接采用';
    source.textContent = '格式校验不代表已查重；创建时由服务器判定重名与敏感词';
  }

  input.addEventListener('input', onManualInput);
  input.addEventListener('keydown', event => {
    if (event.key === 'Enter' && state.validation?.isValid && !goBtn.disabled) {
      event.preventDefault();
      goBtn.click();
    }
  });
  diceBtn.addEventListener('click', () => {
    generateCandidates(true);
    input.focus();
  });
  refreshBtn.addEventListener('click', () => generateCandidates(true));

  function bindOptions(id, key, dataAttribute, onChange) {
    $(id).addEventListener('click', event => {
      const button = event.target.closest('button');
      if (!button) return;
      $(id).querySelectorAll('button').forEach(x => x.classList.toggle('on', x === button));
      state[key] = Number(button.dataset[dataAttribute]);
      onChange();
    });
  }

  bindOptions('styleOptions', 'style', 'style', () => generateCandidates(false));
  bindOptions('lengthOptions', 'length', 'length', () => generateCandidates(false));
  $('sex').addEventListener('click', event => {
    if (event.target.closest('.sex__opt')) generateCandidates(false);
  });

  document.addEventListener('keydown', event => {
    if (event.key.toLowerCase() === 'r' && document.activeElement !== input && !event.ctrlKey && !event.altKey && !event.metaKey) {
      generateCandidates(true);
    }
    if (document.activeElement !== input && ['1', '2', '3'].includes(event.key)) {
      selectCandidate(Number(event.key) - 1);
    }
  });

  meta.textContent = `${data.surnames.length} 姓 · ${data.common.length} 通用字 · ${data.phrases.length} 组美词`;
  window.CcNaming = {
    validate,
    validateCurrent() {
      const result = validate(input.value);
      applyValidation(result);
      return result;
    }
  };

  generateCandidates(false);
  applyValidation(validate(input.value));
})();
