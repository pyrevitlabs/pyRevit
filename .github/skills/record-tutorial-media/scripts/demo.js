(function () {
  if (window.D) { return 'exists'; }
  var cur = document.createElement('div');
  cur.id = 'demo-cursor';
  cur.style.cssText = 'position:fixed;z-index:2147483647;width:28px;height:28px;pointer-events:none;left:60px;top:60px;transition:left .65s cubic-bezier(.4,0,.2,1),top .65s cubic-bezier(.4,0,.2,1);';
  cur.innerHTML = '<svg width="28" height="28" viewBox="0 0 24 24"><path d="M3 2 L3 19 L8 14.5 L11.5 22 L14.5 20.6 L11.2 13.4 L18 13 Z" fill="#fff" stroke="#000" stroke-width="1.4" stroke-linejoin="round"/></svg>';
  document.body.appendChild(cur);
  var st = document.createElement('style');
  st.textContent = '@keyframes dr{from{transform:scale(.2);opacity:.95}to{transform:scale(2.4);opacity:0}}' +
    '.dripple{position:fixed;z-index:2147483646;width:30px;height:30px;margin:-15px 0 0 -15px;border-radius:50%;border:3px solid #ff5a1f;pointer-events:none;animation:dr .6s ease-out forwards}' +
    '.dcaption{position:fixed;left:50%;bottom:26px;transform:translateX(-50%);z-index:2147483645;background:rgba(15,20,30,.92);color:#fff;font:600 17px/1.3 "Segoe UI",sans-serif;padding:10px 20px;border-radius:10px;box-shadow:0 4px 18px rgba(0,0,0,.4);pointer-events:none;max-width:80%;text-align:center}';
  document.head.appendChild(st);

  function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
  function norm(s) { return (s || '').replace(/\s+/g, ' ').trim(); }

  var D = {
    sleep: sleep,
    all: function (sel, root) { return [].slice.call((root || document).querySelectorAll(sel)); },
    byText: function (sel, re, root, nth) {
      var list = D.all(sel, root).filter(function (e) { re.lastIndex = 0; return re.test(norm(e.textContent)) && e.offsetParent !== null; });
      return list[nth || 0] || null;
    },
    caption: function (text) {
      var old = document.querySelector('.dcaption');
      if (old) { old.remove(); }
      if (!text) { return; }
      var c = document.createElement('div');
      c.className = 'dcaption';
      c.textContent = text;
      document.body.appendChild(c);
    },
    moveTo: async function (el, dx, dy) {
      var r = el.getBoundingClientRect();
      cur.style.left = (r.left + (dx === undefined ? Math.min(r.width / 2, 60) : dx)) + 'px';
      cur.style.top = (r.top + (dy === undefined ? r.height / 2 : dy)) + 'px';
      await sleep(750);
    },
    click: async function (el, opts) {
      if (!el) { throw new Error('demo click: element not found'); }
      opts = opts || {};
      var r0 = el.getBoundingClientRect();
      if (r0.top < 40 || r0.bottom > window.innerHeight - 40) {
        el.scrollIntoView({ block: opts.block || 'center', behavior: 'smooth' });
        await sleep(700);
      }
      await D.moveTo(el);
      var r = el.getBoundingClientRect();
      var rp = document.createElement('div');
      rp.className = 'dripple';
      rp.style.left = parseFloat(cur.style.left) + 'px';
      rp.style.top = parseFloat(cur.style.top) + 'px';
      document.body.appendChild(rp);
      setTimeout(function () { rp.remove(); }, 700);
      await sleep(180);
      if (opts.ctrl || opts.shift) {
        el.dispatchEvent(new MouseEvent('click', {
          bubbles: true, cancelable: true, view: window, ctrlKey: !!opts.ctrl, shiftKey: !!opts.shift,
          clientX: r.left + 10, clientY: r.top + r.height / 2
        }));
      } else {
        el.click();
      }
      await sleep(opts.after === undefined ? 600 : opts.after);
    },
    rightClick: async function (el, x, y, after) {
      await D.moveTo(el, x, y);
      var r = el.getBoundingClientRect();
      var cx = r.left + (x === undefined ? r.width / 2 : x), cy = r.top + (y === undefined ? r.height / 2 : y);
      var rp = document.createElement('div');
      rp.className = 'dripple';
      rp.style.left = cx + 'px'; rp.style.top = cy + 'px';
      rp.style.borderColor = '#2a8cff';
      document.body.appendChild(rp);
      setTimeout(function () { rp.remove(); }, 700);
      await sleep(180);
      el.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 2, buttons: 2, clientX: cx, clientY: cy }));
      el.dispatchEvent(new MouseEvent('mouseup', { bubbles: true, button: 2, clientX: cx, clientY: cy }));
      el.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, button: 2, clientX: cx, clientY: cy }));
      await sleep(after === undefined ? 900 : after);
    },
    type: async function (input, text, perChar) {
      await D.moveTo(input, 30);
      input.focus();
      input.value = '';
      for (var i = 0; i < text.length; i++) {
        input.value = text.slice(0, i + 1);
        input.dispatchEvent(new Event('input', { bubbles: true }));
        await sleep(perChar || 110);
      }
      await sleep(500);
    },
    clear: function (input) {
      input.value = '';
      input.dispatchEvent(new Event('input', { bubbles: true }));
    }
  };
  window.D = D;
  return 'installed';
})()
