// The picture of a booking link at work, on the Calendar page and the homepage. The phone is the real booking page with sample content.
const icon = (path, size) => '<svg viewBox="0 0 24 24" width="'+size+'" height="'+size+'" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">'+path+'</svg>';
export const CALENDAR_ICON = '<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4m8-4v4"/>';
export const LINK_ICON = '<path d="M10 14a4 4 0 0 0 5.7 0l3-3A4 4 0 0 0 13 5.3l-1 1"/><path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"/>';
export function bookingLink() {
  return '<p class="booking-link-example">'+icon(LINK_ICON,19)+'<span>your-address<strong>/book/sam/30-minutes</strong></span></p>';
}
export function bookingPicture(above = "") {
  return `<figure class="booking-picture">${above}<img src="./screens/booking-phone.webp" width="296" height="566" alt="A booking page on a phone: a 30-minute call with Sam Taylor, with the days that have free times" loading="lazy" decoding="async" /><figcaption><span class="booking-picture-icon">${icon(CALENDAR_ICON,22)}</span><span><strong>Priya Shah booked a call</strong><small>Wed, Dec 16 at 10:00 AM</small></span></figcaption></figure>`;
}
