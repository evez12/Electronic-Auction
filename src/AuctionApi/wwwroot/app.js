'use strict';

// All user supplied text is rendered with textContent / text nodes (never innerHTML) to prevent XSS.
// The token is kept in sessionStorage (cleared when the tab closes).

const state = {
  token: sessionStorage.getItem('token'),
  user: readJson('user'),
  selectedId: null,
  lot: null,
  listSnapshot: '',
  lotSnapshot: '',
  authMode: 'login',
};

function readJson(key) {
  try { return JSON.parse(sessionStorage.getItem(key) || 'null'); } catch { return null; }
}

const $ = (selector) => document.querySelector(selector);

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value === null || value === undefined || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
    else node.setAttribute(key, value === true ? '' : String(value));
  }
  for (const child of children.flat()) {
    if (child === null || child === undefined || child === false) continue;
    node.append(typeof child === 'object' ? child : document.createTextNode(String(child)));
  }
  return node;
}

const formatMoney = (value) => `${Number(value).toFixed(2)} AZN`;

function formatDuration(ms) {
  const total = Math.max(0, Math.floor(ms / 1000));
  const days = Math.floor(total / 86400);
  const hours = Math.floor((total % 86400) / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const seconds = total % 60;
  const pad = (n) => String(n).padStart(2, '0');
  if (days > 0) return `${days}d ${pad(hours)}h ${pad(minutes)}m`;
  return `${pad(hours)}:${pad(minutes)}:${pad(seconds)}`;
}

function remainingLabel(lot) {
  if (lot.status !== 'Open') return 'Closed';
  const ms = new Date(lot.endsAt).getTime() - Date.now();   // display only; the server decides
  return ms <= 0 ? 'Ended' : formatDuration(ms);
}

// ---------- API ----------

class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

function describeError(status, data) {
  if (data && data.errors) {
    const first = Object.values(data.errors).flat()[0];
    if (first) return first;
  }
  if (data && data.title) return data.title;
  if (status === 401) return 'Please sign in again.';
  if (status === 403) return 'You are not allowed to do this.';
  if (status === 429) return 'Too many requests. Wait a moment and try again.';
  return 'Something went wrong. Please try again.';
}

async function api(path, { method = 'GET', body } = {}) {
  const headers = {};
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  if (state.token) headers['Authorization'] = `Bearer ${state.token}`;

  const response = await fetch(`/api${path}`, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  });

  const text = await response.text();
  let data = null;
  if (text) {
    try { data = JSON.parse(text); } catch { data = null; }
  }

  if (!response.ok) {
    if (response.status === 401 && state.token) signOut(false);   // token expired or invalid
    throw new ApiError(response.status, describeError(response.status, data));
  }
  return data;
}

// ---------- Feedback ----------

let toastTimer;
function toast(message, isError = false) {
  const node = $('#toast');
  node.textContent = message;
  node.className = isError ? 'toast error' : 'toast';
  node.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { node.hidden = true; }, 4000);
}

// ---------- Session ----------

function isSeller(lot) {
  return !!state.user && lot.sellerName.toLowerCase() === state.user.username.toLowerCase();
}

function renderSession() {
  const box = $('#session');
  box.replaceChildren();
  if (state.user) {
    box.append(
      el('span', { class: 'who', text: `${state.user.username} (${state.user.role})` }),
      el('button', { type: 'button', class: 'ghost', text: 'Sign out', onclick: () => signOut(true) }),
    );
  } else {
    box.append(
      el('button', { type: 'button', class: 'ghost', text: 'Sign in', onclick: () => openAuth('login') }),
      el('button', { type: 'button', class: 'primary', text: 'Create account', onclick: () => openAuth('register') }),
    );
  }
  $('#new-lot-btn').hidden = !state.user;
}

function signOut(manual) {
  state.token = null;
  state.user = null;
  sessionStorage.removeItem('token');
  sessionStorage.removeItem('user');
  renderSession();
  state.lotSnapshot = '';
  loadLot();
  toast(manual ? 'Signed out.' : 'Your session expired. Please sign in again.', !manual);
}

function openAuth(mode) {
  state.authMode = mode;
  const register = mode === 'register';
  $('#auth-title').textContent = register ? 'Create account' : 'Sign in';
  $('#auth-submit').textContent = register ? 'Create account' : 'Sign in';
  $('#auth-switch').textContent = register ? 'I already have an account' : 'Create a new account';
  $('#email-row').hidden = !register;
  $('#auth-email').required = register;
  $('#auth-hint').hidden = !register;
  $('#auth-password').setAttribute('autocomplete', register ? 'new-password' : 'current-password');
  $('#auth-error').hidden = true;
  $('#auth-dialog').showModal();
}

async function onAuthSubmit(event) {
  event.preventDefault();
  const username = $('#auth-username').value.trim();
  const password = $('#auth-password').value;
  const errorBox = $('#auth-error');
  errorBox.hidden = true;

  try {
    if (state.authMode === 'register') {
      await api('/auth/register', { method: 'POST', body: { username, email: $('#auth-email').value.trim(), password } });
    }
    const login = await api('/auth/login', { method: 'POST', body: { username, password } });
    state.token = login.accessToken;
    state.user = { username: login.username, role: login.role };
    sessionStorage.setItem('token', state.token);
    sessionStorage.setItem('user', JSON.stringify(state.user));
    $('#auth-form').reset();
    $('#auth-dialog').close();
    renderSession();
    state.lotSnapshot = '';
    toast(`Welcome, ${login.username}.`);
    await refresh();
  } catch (error) {
    errorBox.textContent = error.message;
    errorBox.hidden = false;
  }
}

// ---------- Auction list ----------

function listLabel(auction) {
  return auction.status === 'Open' ? `Time left: ${remainingLabel(auction)}` : 'Closed';
}

async function loadList() {
  const params = new URLSearchParams({ status: $('#status-filter').value });
  const search = $('#search-input').value.trim();
  if (search) params.set('search', search);

  try {
    const items = await api(`/auctions?${params}`);
    const snapshot = JSON.stringify(items) + state.selectedId;
    if (snapshot === state.listSnapshot) return;
    state.listSnapshot = snapshot;
    renderList(items);
  } catch (error) {
    toast(error.message, true);
  }
}

function renderList(items) {
  const list = $('#lot-list');
  list.replaceChildren();
  if (items.length === 0) {
    list.append(el('li', { class: 'empty', text: 'No auctions found. Change the filter or start a new auction.' }));
    return;
  }
  for (const auction of items) {
    const selected = auction.id === state.selectedId;
    list.append(el('li', {},
      el('button', {
        type: 'button',
        class: selected ? 'lot-item selected' : 'lot-item',
        onclick: () => selectLot(auction.id),
      },
        el('span', { class: 'lot-title', text: auction.title }),
        el('span', { class: 'lot-price', text: formatMoney(auction.currentPrice) }),
        el('span', { class: 'lot-meta', text: `${listLabel(auction)} · ${auction.bidCount} bids` }),
      ),
    ));
  }
}

// ---------- Auction detail ----------

async function selectLot(id) {
  state.selectedId = id;
  state.lotSnapshot = '';
  state.listSnapshot = '';
  await loadLot();
  await loadList();
}

async function loadLot() {
  const view = $('#lot-view');
  if (!state.selectedId) return;
  try {
    const [lot, bids] = await Promise.all([
      api(`/auctions/${state.selectedId}`),
      api(`/auctions/${state.selectedId}/bids`),
    ]);
    const snapshot = JSON.stringify([lot, bids, state.user && state.user.username]);
    state.lot = lot;
    if (snapshot === state.lotSnapshot) return;
    state.lotSnapshot = snapshot;
    renderLot(lot, bids);
  } catch (error) {
    if (error.status === 404) {
      state.selectedId = null;
      state.lot = null;
      view.replaceChildren(el('p', { class: 'empty', text: 'This auction no longer exists.' }));
    } else {
      toast(error.message, true);
    }
  }
}

function renderLot(lot, bids) {
  const typed = $('#bid-amount') ? $('#bid-amount').value : '';
  const open = lot.status === 'Open';
  const finalPrice = lot.winningPrice ?? lot.currentPrice;

  const parts = [
    el('header', { class: 'lot-head' },
      el('h2', { text: lot.title }),
      el('p', { class: 'seller', text: `Seller: ${lot.sellerName}` }),
    ),
    lot.description ? el('p', { class: 'desc', text: lot.description }) : null,
    el('div', { class: open ? 'price-panel' : 'price-panel is-closed' },
      el('div', {},
        el('p', { class: 'label', text: open ? 'Current price' : 'Final price' }),
        el('p', { class: 'price', text: formatMoney(open ? lot.currentPrice : finalPrice) }),
      ),
      el('div', {},
        el('p', { class: 'label', text: 'Time left' }),
        el('p', { id: 'countdown', class: 'countdown', text: remainingLabel(lot) }),
      ),
    ),
    open ? null : el('p', {
      class: 'winner',
      text: lot.winnerName ? `Winner: ${lot.winnerName}` : 'Closed without bids.',
    }),
    el('div', { class: 'actions' }, bidControl(lot), ownerControl(lot)),
    historySection(lot, bids),
  ].filter(Boolean);

  $('#lot-view').replaceChildren(...parts);
  if (typed && $('#bid-amount')) $('#bid-amount').value = typed;
}

function bidControl(lot) {
  if (lot.status !== 'Open') return null;
  if (!state.user) return el('p', { class: 'hint', text: 'Sign in to place a bid.' });
  if (isSeller(lot)) return el('p', { class: 'hint', text: 'You cannot bid on your own auction.' });

  const input = el('input', {
    id: 'bid-amount', type: 'number', step: '0.01', min: '0.01', required: true, inputmode: 'decimal',
    placeholder: `More than ${lot.currentPrice.toFixed(2)}`, 'aria-label': 'Your bid in AZN',
  });
  const form = el('form', { class: 'bid-form' }, input, el('button', { type: 'submit', class: 'primary', text: 'Place bid' }));
  form.addEventListener('submit', onBid);
  return form;
}

function ownerControl(lot) {
  if (lot.status !== 'Open' || !state.user) return null;
  if (!isSeller(lot) && state.user.role !== 'Admin') return null;
  return el('button', { type: 'button', class: 'danger', text: 'End auction now', onclick: onClose });
}

function historySection(lot, bids) {
  const rows = bids.map((bid) => el('tr', {},
    el('td', { class: 'num', text: bid.sequence }),
    el('td', { text: bid.bidderName }),
    el('td', { class: 'num', text: formatMoney(bid.amount) }),
    el('td', { text: new Date(bid.placedAt).toLocaleString() }),
    el('td', { class: 'hash', text: bid.hash.slice(0, 10) }),
  ));

  const table = bids.length === 0
    ? el('p', { class: 'empty', text: 'No bids yet. The first bid must be higher than the starting price.' })
    : el('div', { class: 'table-wrap' },
        el('table', {},
          el('thead', {}, el('tr', {},
            el('th', { class: 'num', text: '#' }), el('th', { text: 'Bidder' }), el('th', { class: 'num', text: 'Amount' }),
            el('th', { text: 'Time' }), el('th', { text: 'Chain hash' }))),
          el('tbody', {}, rows)));

  return el('section', { class: 'history' },
    el('div', { class: 'history-head' },
      el('h3', { text: 'Bid history' }),
      el('button', { type: 'button', text: 'Verify history', onclick: onVerify }),
    ),
    table,
    el('p', { id: 'verify-result', class: 'verify-result', 'aria-live': 'polite' }),
  );
}

// ---------- Actions ----------

async function onBid(event) {
  event.preventDefault();
  const amount = Number($('#bid-amount').value);
  try {
    await api(`/auctions/${state.selectedId}/bids`, { method: 'POST', body: { amount } });
    $('#bid-amount').value = '';
    toast('Bid placed.');
  } catch (error) {
    toast(error.message, true);
  }
  await refresh(true);
}

async function onClose() {
  if (!window.confirm('End this auction now? The highest bidder becomes the winner.')) return;
  try {
    await api(`/auctions/${state.selectedId}/close`, { method: 'POST' });
    toast('Auction closed.');
  } catch (error) {
    toast(error.message, true);
  }
  await refresh(true);
}

async function onVerify() {
  const out = $('#verify-result');
  try {
    const report = await api(`/auctions/${state.selectedId}/bids/verify`);
    out.textContent = report.valid
      ? `Bid history verified: ${report.checkedBids} bids, chain intact.`
      : `Tampering detected at bid #${report.firstInvalidSequence}: ${report.message}`;
    out.className = report.valid ? 'verify-result ok' : 'verify-result bad';
  } catch (error) {
    toast(error.message, true);
  }
}

async function onLotSubmit(event) {
  event.preventDefault();
  const errorBox = $('#lot-error');
  errorBox.hidden = true;
  const minutes = Number($('#lot-duration').value);
  try {
    const created = await api('/auctions', {
      method: 'POST',
      body: {
        title: $('#lot-title').value.trim(),
        description: $('#lot-description').value.trim(),
        startingPrice: Number($('#lot-price').value),
        endsAt: new Date(Date.now() + minutes * 60000).toISOString(),
      },
    });
    $('#lot-form').reset();
    $('#lot-dialog').close();
    toast('Auction started.');
    $('#status-filter').value = 'open';
    await selectLot(created.id);
  } catch (error) {
    errorBox.textContent = error.message;
    errorBox.hidden = false;
  }
}

async function refresh(force = false) {
  if (force) { state.lotSnapshot = ''; state.listSnapshot = ''; }
  await Promise.all([loadList(), loadLot()]);
}

// ---------- Wiring ----------

$('#auth-form').addEventListener('submit', onAuthSubmit);
$('#auth-cancel').addEventListener('click', () => $('#auth-dialog').close());
$('#auth-switch').addEventListener('click', () => openAuth(state.authMode === 'login' ? 'register' : 'login'));
$('#new-lot-btn').addEventListener('click', () => { $('#lot-error').hidden = true; $('#lot-dialog').showModal(); });
$('#lot-cancel').addEventListener('click', () => $('#lot-dialog').close());
$('#lot-form').addEventListener('submit', onLotSubmit);
$('#search-form').addEventListener('submit', (event) => { event.preventDefault(); state.listSnapshot = ''; loadList(); });
$('#status-filter').addEventListener('change', () => { state.listSnapshot = ''; loadList(); });

setInterval(() => {
  const node = $('#countdown');
  if (node && state.lot) node.textContent = remainingLabel(state.lot);
}, 1000);

setInterval(() => { if (!document.hidden) refresh(); }, 3000);

renderSession();
refresh();
