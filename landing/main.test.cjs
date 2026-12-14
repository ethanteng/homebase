const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');

// The landing page's main.js, with `buttons` buy buttons on the page, and the teaser's player
// when `teaser` is given. `observers` collects each IntersectionObserver main.js makes.
function page({ buttons = 1, hrefs, teaser = null, reducedMotion = false, saveData = false, observing = true, search = '', sessionStorage, analytics, hostname = 'www.uncloud.life' } = {}) {
  const links = Array.from({ length: buttons }, (_, i) => {
    const link = {
      href: hrefs ? hrefs[i] : '/buy',
      listeners: {},
      getAttribute(name) { return name === 'href' ? this.href : null; },
      setAttribute(name, value) { if (name === 'href') this.href = value; },
      addEventListener(type, fn) { this.listeners[type] = fn; },
    };
    link.click = () => link.listeners.click();
    return link;
  });
  const listeners = {};
  const on = (type, fn) => { listeners[type] = fn; };
  const observers = [];
  class IntersectionObserver {
    constructor(callback, options) { Object.assign(this, { callback, options, targets: [], disconnected: false }); observers.push(this); }
    observe(target) { this.targets.push(target); }
    disconnect() { this.disconnected = true; }
  }
  const store = new Map();
  const window = {
    dataLayer: [],
    matchMedia: () => ({ matches: reducedMotion, addEventListener() {} }),
    addEventListener: on,
    navigator: { connection: { saveData } },
    location: { search, hostname, href: `https://${hostname}/${search}` },
    gtag: analytics,
    sessionStorage: sessionStorage || {
      getItem: (key) => store.has(key) ? store.get(key) : null,
      setItem: (key, value) => store.set(key, String(value)),
    },
    ...(observing ? { IntersectionObserver } : {}),
  };
  const document = {
    querySelectorAll: (selector) => selector === '[data-buy]' ? links : [],
    querySelector: (selector) => selector === '.video-card__player iframe' ? teaser : null,
    addEventListener: on,
  };
  vm.runInNewContext(fs.readFileSync(__dirname + '/main.js', 'utf8'), {
    document,
    window,
    URL,
    URLSearchParams,
  });
  return {
    observers,
    /** Tells main.js's observer the teaser is (or isn't) half on screen. */
    see: (isIntersecting = true) => observers[0].callback([{ isIntersecting, target: teaser }]),
    links,
    events: () => window.dataLayer.map(e => e.event),
    measurementCookie: () => document.cookie,
  };
}

test('a click on a buy button records cta_click', () => {
  const p = page();
  assert.deepEqual(p.events(), []);
  p.links[0].click();
  assert.deepEqual(p.events(), ['cta_click']);
});

test('with three buy buttons on the page, any one counts, once per page view', () => {
  const p = page({ buttons: 3 });
  p.links[2].click();
  p.links[2].click();
  p.links[0].click();
  assert.deepEqual(p.events(), ['cta_click']);
});

test('the active Analytics session stays in a short-lived checkout cookie on production', async () => {
  const analytics = (command, measurementId, field, callback) => {
    assert.equal(command, 'get');
    assert.equal(measurementId, 'G-233MB44VRQ');
    callback({ client_id: '123.456', session_id: '1790000000' }[field]);
  };
  const production = page({ analytics, search: '?utm_campaign=uncloud_mac_v2' });
  const preview = page({ analytics, hostname: 'preview.vercel.app' });
  await new Promise(setImmediate);
  assert.equal(production.measurementCookie(), '__Secure-uncloud-measurement=123.456|1790000000; Path=/buy; Max-Age=1800; Secure; SameSite=Lax');
  assert.equal(production.links[0].href, '/buy?utm_campaign=uncloud_mac_v2');
  assert.equal(preview.measurementCookie(), undefined);
});

test('the teaser starts, muted, once half of it is on screen', () => {
  const teaser = { src: '/video/embed' };
  const p = page({ teaser });
  assert.equal(p.observers.length, 1);
  assert.equal(p.observers[0].options.threshold, 0.5);
  assert.deepEqual(p.observers[0].targets, [teaser]);
  p.see(false);
  assert.equal(teaser.src, '/video/embed');
  p.see();
  assert.equal(teaser.src, '/video/embed?autoplay=1');
  assert.ok(p.observers[0].disconnected);
});

test('the teaser waits for Play for anyone who asks for less motion or data', () => {
  for (const options of [{ reducedMotion: true }, { saveData: true }, { observing: false }]) {
    const teaser = { src: '/video/embed' };
    const p = page({ teaser, ...options });
    assert.equal(p.observers.length, 0, JSON.stringify(options));
    assert.equal(teaser.src, '/video/embed');
  }
});

test('a page without the teaser watches for nothing', () => {
  assert.equal(page().observers.length, 0);
});

test('the campaign on the address is copied onto buy links and remembered', () => {
  const memory = {
    saved: null,
    getItem() { return this.saved; },
    setItem(key, value) { assert.equal(key, 'uncloud-campaign'); this.saved = String(value); },
  };
  const arrived = page({
    buttons: 2,
    hrefs: ['/buy', '/faq'],
    search: '?utm_source=hn&utm_campaign=show&email=a@b.c&utm_content=' + 'y'.repeat(150),
    sessionStorage: memory,
  });
  assert.equal(arrived.links[0].href, '/buy?utm_source=hn&utm_campaign=show&utm_content=' + 'y'.repeat(100));
  assert.equal(arrived.links[1].href, '/faq');
  assert.equal(memory.saved, 'utm_source=hn&utm_campaign=show&utm_content=' + 'y'.repeat(100));

  const later = page({ sessionStorage: memory });
  assert.equal(later.links[0].href, '/buy?utm_source=hn&utm_campaign=show&utm_content=' + 'y'.repeat(100));
  later.links[0].click();
  assert.deepEqual(later.events(), ['cta_click']);
});

test('a blocked store still puts this page\'s campaign on its buy links', () => {
  const blocked = {
    getItem() { throw new Error('blocked'); },
    setItem() { throw new Error('blocked'); },
  };
  const arrived = page({ search: '?utm_source=hn&ref=friends', sessionStorage: blocked });
  assert.equal(arrived.links[0].href, '/buy?utm_source=hn&ref=friends');
  arrived.links[0].click();
  assert.deepEqual(arrived.events(), ['cta_click']);

  const later = page({ sessionStorage: blocked });
  assert.equal(later.links[0].href, '/buy');
  later.links[0].click();
  assert.deepEqual(later.events(), ['cta_click']);
});
