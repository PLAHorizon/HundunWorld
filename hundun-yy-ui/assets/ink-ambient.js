/* ============================================================
   混沌世界 HundunWorld · 水墨动态底图注入
   单个文件被所有页面引用，避免逐页复制大段 SVG。
   注入后层级：body > .ink-ambient (z-index:0) > .ink-game-root 内容
   ============================================================ */
(function () {
  if (document.querySelector('.ink-ambient')) return;

  var MOUNTAINS = ''
    + '<svg class="ia-mountains" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMax slice" aria-hidden="true">'
    + '<defs>'
    + '<linearGradient id="iaMtnNear" x1="0" y1="0" x2="0" y2="1">'
    + '<stop offset="0%" stop-color="#0b1016" stop-opacity=".92"/>'
    + '<stop offset="62%" stop-color="#080b0f" stop-opacity=".96"/>'
    + '<stop offset="100%" stop-color="#05070a" stop-opacity="1"/>'
    + '</linearGradient>'
    + '<radialGradient id="iaHorizonGlow" cx="50%" cy="50%" r="50%">'
    + '<stop offset="0%" stop-color="#b9cee6" stop-opacity=".26"/>'
    + '<stop offset="60%" stop-color="#9fb6d2" stop-opacity=".12"/>'
    + '<stop offset="100%" stop-color="#9fb6d2" stop-opacity="0"/>'
    + '</radialGradient>'
    + '<filter id="iaSoftEdge" x="-30%" y="-40%" width="160%" height="200%"><feGaussianBlur stdDeviation="6"/></filter>'
    + '</defs>'
    + '<ellipse cx="760" cy="800" rx="900" ry="150" fill="url(#iaHorizonGlow)"/>'
    + '<ellipse cx="300" cy="860" rx="620" ry="120" fill="url(#iaHorizonGlow)" opacity=".7"/>'
    + '<g class="ia-mtn ia-mtn-2" filter="url(#iaSoftEdge)" opacity=".96">'
    + '<path d="M-80,980 Q40,890 180,924 Q330,830 470,900 Q610,848 740,916 Q880,860 1010,922 Q1150,872 1290,928 Q1420,888 1540,934 Q1640,916 1720,936 L1720,1000 L-80,1000 Z" fill="url(#iaMtnNear)"/>'
    + '</g>'
    + '<path d="M-80,980 Q40,890 180,924 Q330,830 470,900 Q610,848 740,916 Q880,860 1010,922 Q1150,872 1290,928 Q1420,888 1540,934 Q1640,916 1720,936" fill="none" stroke="#c3d6ea" stroke-opacity=".18" stroke-width="2" filter="url(#iaSoftEdge)"/>'
    + '</svg>';

  var MIST = ''
    + '<svg class="ia-mist" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">'
    + '<defs>'
    + '<filter id="iaMistF" x="-40%" y="-50%" width="180%" height="200%"><feGaussianBlur stdDeviation="34"/></filter>'
    + '<radialGradient id="iaMistG" cx="50%" cy="50%" r="50%">'
    + '<stop offset="0%" stop-color="#acc1da" stop-opacity=".5"/>'
    + '<stop offset="100%" stop-color="#a8bdd6" stop-opacity="0"/>'
    + '</radialGradient>'
    + '</defs>'
    + '<g class="ia-mist-a"><g filter="url(#iaMistF)">'
    + '<ellipse cx="360" cy="250" rx="440" ry="80" fill="url(#iaMistG)"/>'
    + '<ellipse cx="900" cy="170" rx="380" ry="64" fill="url(#iaMistG)" opacity=".75"/>'
    + '</g></g>'
    + '<g class="ia-mist-b"><g filter="url(#iaMistF)">'
    + '<ellipse cx="1180" cy="620" rx="460" ry="94" fill="url(#iaMistG)" opacity=".8"/>'
    + '<ellipse cx="500" cy="720" rx="400" ry="78" fill="url(#iaMistG)" opacity=".6"/>'
    + '</g></g>'
    + '</svg>';

  var BIRDS = ''
    + '<svg class="ia-birds" viewBox="0 0 460 140" fill="none" stroke="#cdd9e8" stroke-width="1.8" stroke-linecap="round" opacity=".4" aria-hidden="true">'
    + '<g class="ia-bird-drift">'
    + '<path d="M30,70 q10,-7 20,0 q10,-7 20,0"/>'
    + '<path d="M104,44 q8,-5.6 16,0 q8,-5.6 16,0" opacity=".85"/>'
    + '<path d="M150,66 q7,-5 14,0 q7,-5 14,0" opacity=".7"/>'
    + '<path d="M196,36 q6,-4.4 12,0 q6,-4.4 12,0" opacity=".55"/>'
    + '<path d="M236,58 q5.6,-4 11.2,0 q5.6,-4 11.2,0" opacity=".45"/>'
    + '<path d="M300,84 q9,-6.4 18,0 q9,-6.4 18,0" opacity=".8"/>'
    + '<path d="M352,56 q7,-5 14,0 q7,-5 14,0" opacity=".6"/>'
    + '</g></svg>';

  var DROP = ''
    + '<svg class="ia-drop" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">'
    + '<circle cx="250" cy="120" r="0"><animate attributeName="r" values="2;76" dur="9s" repeatCount="indefinite"/>'
    + '<animate attributeName="opacity" values=".5;0" dur="9s" repeatCount="indefinite"/>'
    + '<animate attributeName="stroke-width" values="1.2;0.2" dur="9s" repeatCount="indefinite"/></circle>'
    + '<circle cx="250" cy="120" r="0"><animate attributeName="r" values="2;76" dur="9s" begin="3.2s" repeatCount="indefinite"/>'
    + '<animate attributeName="opacity" values=".4;0" dur="9s" begin="3.2s" repeatCount="indefinite"/></circle>'
    + '<circle cx="1340" cy="220" r="0"><animate attributeName="r" values="2;60" dur="11s" begin="1.5s" repeatCount="indefinite"/>'
    + '<animate attributeName="opacity" values=".38;0" dur="11s" begin="1.5s" repeatCount="indefinite"/></circle>'
    + '<circle cx="900" cy="820" r="0"><animate attributeName="r" values="2;68" dur="13s" begin="5s" repeatCount="indefinite"/>'
    + '<animate attributeName="opacity" values=".32;0" dur="13s" begin="5s" repeatCount="indefinite"/></circle>'
    + '</svg>';

  var BAMBOO = ''
    + '<svg class="ia-bamboo" viewBox="0 0 1600 900" preserveAspectRatio="xMinYMax slice" aria-hidden="true">'
    + '<defs><linearGradient id="iaInkStroke" x1="0" y1="1" x2="1" y2="0">'
    + '<stop offset="0%" stop-color="#c3d3e6" stop-opacity=".38"/>'
    + '<stop offset="45%" stop-color="#8496ac" stop-opacity=".3"/>'
    + '<stop offset="100%" stop-color="#465364" stop-opacity="0"/>'
    + '</linearGradient></defs>'
    + '<g class="ia-sway" fill="none" stroke="url(#iaInkStroke)" stroke-linecap="round">'
    + '<path class="ia-branch" d="M-20,900 C58,782 92,700 132,600 C168,506 192,430 238,340" stroke-width="8"/>'
    + '<path class="ia-branch" d="M132,600 C198,592 242,570 302,520" stroke-width="4" style="animation-delay:.9s"/>'
    + '<path class="ia-branch" d="M188,440 C242,430 288,404 332,360" stroke-width="3.2" style="animation-delay:1.3s"/>'
    + '<path class="ia-branch" d="M98,700 C42,690 -8,664 -58,620" stroke-width="3" style="animation-delay:1.1s"/>'
    + '</g>'
    + '<g fill="#a9bccf" opacity=".2" class="ia-sway">'
    + '<path d="M238,340 C270,300 318,284 374,296 C332,316 290,332 238,340 Z"/>'
    + '<path d="M238,340 C272,352 302,392 308,436 C284,404 256,372 238,340 Z"/>'
    + '<path d="M302,520 C340,494 390,486 436,502 C394,516 346,522 302,520 Z"/>'
    + '<path d="M302,520 C324,540 340,574 342,608 C320,582 304,552 302,520 Z" opacity=".8"/>'
    + '<path d="M332,360 C368,336 414,330 454,344 C414,356 368,362 332,360 Z" opacity=".8"/>'
    + '<path d="M-58,620 C-30,596 0,586 36,586 C4,606 -26,616 -58,620 Z" opacity=".7"/>'
    + '</g></svg>';

  var GRAIN = ''
    + '<svg class="ia-grain" viewBox="0 0 1600 900" preserveAspectRatio="none" aria-hidden="true">'
    + '<filter id="iaGrainF">'
    + '<feTurbulence type="fractalNoise" baseFrequency="0.85" numOctaves="3" seed="5" stitchTiles="stitch"/>'
    + '<feColorMatrix type="saturate" values="0"/>'
    + '</filter>'
    + '<rect width="1600" height="900" filter="url(#iaGrainF)" opacity=".1"/>'
    + '</svg>';

  var BLOTS = ''
    + '<div class="ia-blot" style="left:-10%;top:-4%;width:48vw;height:42vw;max-width:640px;max-height:560px;background:radial-gradient(circle,rgba(118,142,172,.30),transparent 66%);animation-delay:-4s"></div>'
    + '<div class="ia-blot" style="right:-12%;top:2%;width:42vw;height:40vw;max-width:580px;max-height:560px;background:radial-gradient(circle,rgba(128,108,82,.22),transparent 68%);animation-delay:-11s"></div>'
    + '<div class="ia-blot" style="left:30%;bottom:-20%;width:54vw;height:40vw;max-width:740px;max-height:540px;background:radial-gradient(circle,rgba(70,86,108,.30),transparent 70%);animation-delay:-7s;animation-duration:28s"></div>';

  var html = '<div class="ink-ambient" aria-hidden="true">'
    + MOUNTAINS + MIST + BLOTS
    + '<div class="ia-wash"></div>'
    + BIRDS
    + '<div class="ia-moon"></div>'
    + DROP + BAMBOO + GRAIN
    + '<div class="ia-motes"></div>'
    + '</div>';

  function mount() {
    var wrap = document.createElement('div');
    wrap.innerHTML = html;
    var node = wrap.firstChild;
    document.body.insertBefore(node, document.body.firstChild);

    // 飘落墨屑
    var host = node.querySelector('.ia-motes');
    var frag = document.createDocumentFragment();
    for (var i = 0; i < 18; i++) {
      var m = document.createElement('span');
      var size = 1 + Math.random() * 2.4;
      m.className = 'ia-mote';
      m.style.cssText = 'left:' + (Math.random() * 100) + '%;'
        + 'width:' + size + 'px;height:' + size + 'px;'
        + 'opacity:' + (0.15 + Math.random() * 0.4) + ';'
        + 'animation-duration:' + (20 + Math.random() * 26) + 's;'
        + 'animation-delay:' + (-Math.random() * 30) + 's;'
        + 'filter:blur(' + (Math.random() > 0.6 ? 1 : 0) + 'px);';
      frag.appendChild(m);
    }
    host.appendChild(frag);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', mount);
  } else {
    mount();
  }
})();
