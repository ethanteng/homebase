const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');

const read = (name) => fs.readFileSync(`${__dirname}/${name}`, 'utf8');
const home = read('index.html');
const postcard = home.slice(home.indexOf('<section class="signup-band"'), home.indexOf('<section class="home-band pricing-band'));
const card = home.slice(home.indexOf('<aside class="signup-card"'), home.indexOf('</aside>'));

test('the postcard sits between the founder story and the price, and the card starts hidden', () => {
  assert.ok(home.indexOf('id="founder-heading"') < home.indexOf('class="postcard"'));
  assert.ok(home.indexOf('class="postcard"') < home.indexOf('id="pricing-heading"'));
  assert.match(card, /^<aside class="signup-card"[^>]* hidden>/);
});

test('both boxes make the same offer, with its conditions and a link to the privacy policy', () => {
  for (const box of [postcard, card]) {
    assert.ok(box.includes('Keep a secure offsite backup of your Uncloud, in case your Mac ever breaks.'));
    assert.ok(box.includes('Get 6 months free</button>'));
    assert.ok(box.includes('<span class="signup-wide">Yours when you buy Uncloud. Free offsite backup up to 1&nbsp;TB for 6&nbsp;months, then from $5 a month if you want to keep it.</span><span class="signup-narrow">Free when you buy Uncloud, up to 1&nbsp;TB for 6&nbsp;months.</span>'));
    assert.ok(box.includes('<a href="/privacy">Privacy</a>'));
    assert.ok(box.includes('Use this same email address when you buy Uncloud.'));
    assert.match(box, /<form class="signup-form" method="post" action="\/api\/signup">/);
    assert.match(box, /data-signup-saved hidden[\s\S]*30-day <span>money-back<\/span> guarantee\./);
  }
  assert.match(read('backup-pricing.html'), /<th scope="row">1 TB<\/th><td>\$5<\/td>/, 'the $5 in the small print is out of date');
});

test('the privacy policy covers the signup', () => {
  const privacy = read('privacy.html');
  assert.match(privacy, /<strong>Email signup\.<\/strong>.*MailerLite.*emails about Uncloud/);
  assert.doesNotMatch(privacy, /when Uncloud is ready|LaunchList signup form/);
});
