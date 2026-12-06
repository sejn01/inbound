const statusElement = document.getElementById('status');
const themeToggle = document.getElementById('themeToggle');
const apiKeyInput = null;
const API_KEY = 'promijeni-ovaj-api-kljuc';
const form = document.getElementById('shipmentForm');
const tableBody = document.getElementById('shipmentRows');
let scanner = null;
let lastScanned = '';
let shipments = [];
let editingRow = null;

function updateThemeToggle() {
  const isDark = document.documentElement.dataset.theme === 'dark';
  const nextThemeLabel = isDark ? 'svijetli' : 'tamni';
  themeToggle.setAttribute('aria-pressed', String(isDark));
  themeToggle.setAttribute('aria-label', `Prebaci na ${nextThemeLabel} način`);
  themeToggle.title = `Prebaci na ${nextThemeLabel} način`;
}

themeToggle.addEventListener('click', () => {
  const nextTheme = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
  document.documentElement.dataset.theme = nextTheme;
  localStorage.setItem('shipment-theme', nextTheme);
  updateThemeToggle();
});
updateThemeToggle();

function apiHeaders() {
  return { 'Content-Type': 'application/json', 'X-API-Key': API_KEY };
}

function normalizeKey(key) {
  return key.normalize('NFD').replace(/[\u0300-\u036f]/g, '')
    .toLowerCase().replace(/[^a-z0-9]/g, '');
}

function parseShipment(value) {
  const aliases = {
    prevoznik: ['prevoznik', 'carrier'],
    posiljka: ['posiljka', 'posaljka', 'shipment', 'package'],
    brojkoleta: ['brojkoleta', 'brojkoleta', 'koleta', 'parcelcount'],
    tezina: ['tezina', 'težina', 'tezina', 'weight'],
    destinacija: ['destinacija', 'destination'],
    brojposiljke: ['brojposiljke', 'shipmentnumber', 'trackingnumber', 'awb']
  };

  let parsed = null;
  try {
    const candidate = JSON.parse(value);
    if (candidate && typeof candidate === 'object' && !Array.isArray(candidate)) parsed = candidate;
  } catch { }

  if (!parsed) {
    parsed = {};
    const content = value.replace(/^\(?/, '').replace(/\)?$/, '');
    const parts = content.split(/[,;]/);
    for (const part of parts) {
      const separator = part.indexOf(':');
      if (separator < 0) continue;
      const key = part.slice(0, separator).trim();
      const val = part.slice(separator + 1).trim();
      if (key) parsed[key] = val;
    }
  }

  const result = {};
  for (const [field, names] of Object.entries(aliases)) {
    const found = Object.entries(parsed).find(([key]) =>
      names.includes(normalizeKey(key))
    );
    if (found) result[field] = String(found[1]).trim();
  }
  return result;
}

function fillForm(data) {
  form.elements['Prevoznik'].value = data.prevoznik || '';
  form.elements['Posiljka'].value = data.posiljka || '';
  form.elements['Broj posiljke'].value = data.brojposiljke || '';
  form.elements['Broj koleta'].value = data.brojkoleta || '';
  form.elements['Tezina'].value = data.tezina || '';
  form.elements['Destinacija'].value = data.destinacija || '';
}

async function loadShipments() {
  try {
    const response = await fetch('/api/records/list', { method: 'POST', headers: apiHeaders() });
    if (!response.ok) throw new Error('Nije moguće učitati tabelu');
    shipments = await response.json();
    renderTable();
  } catch (error) {
    statusElement.textContent = error.message;
  }
}

function renderTable() {
  tableBody.innerHTML = '';
  if (!shipments.length) {
    tableBody.innerHTML = '<tr><td class="empty" colspan="8">Nema skeniranih pošiljki</td></tr>';
    return;
  }

  for (const shipment of shipments) {
    const row = document.createElement('tr');
    row.innerHTML = `
      <td>${escapeHtml(shipment.Prevoznik || '')}</td>
      <td>${escapeHtml(shipment.Posiljka || '')}</td>
      <td>${escapeHtml(shipment['Broj posiljke'] || '')}</td>
      <td>${escapeHtml(shipment['Broj koleta'] ?? '')}</td>
      <td>${escapeHtml(shipment.Tezina || '')}</td>
      <td>${escapeHtml(shipment.Destinacija || '')}</td>
      <td>${escapeHtml(formatSkenirano(shipment.SkeniranoUTC))}</td>
      <td>
        <button type="button" data-edit-row="${shipment.row}">Uredi</button>
        <button type="button" class="danger" data-delete-row="${shipment.row}" title="Obriši pošiljku">X</button>
      </td>`;
    tableBody.appendChild(row);
  }

  tableBody.querySelectorAll('[data-edit-row]').forEach(button => {
    button.addEventListener('click', () => {
      const shipment = shipments.find(item => String(item.row) === button.dataset.editRow);
      if (shipment) {
        editingRow = shipment.row;
        fillForm({
          prevoznik: shipment.Prevoznik,
          posiljka: shipment.Posiljka,
          brojposiljke: shipment['Broj posiljke'],
          brojkoleta: shipment['Broj koleta'],
          tezina: shipment.Tezina,
          destinacija: shipment.Destinacija
        });
        form.querySelector('button[type="submit"]').textContent = 'Sačuvaj izmjene';
        statusElement.textContent = `Uređuje se pošiljka iz reda ${editingRow}.`;
      }
    });
  });

  tableBody.querySelectorAll('[data-delete-row]').forEach(button => {
    button.addEventListener('click', async () => {
      const shipment = shipments.find(item => String(item.row) === button.dataset.deleteRow);
      if (!shipment) return;
      if (!confirm(`Obrisati pošiljku ${shipment['Broj posiljke'] || ''}?`)) return;

      try {
        const response = await fetch(`/api/records/${button.dataset.deleteRow}/delete`, {
          method: 'POST', headers: apiHeaders()
        });
        const result = await response.json();
        if (!response.ok) throw new Error(result.error || 'Brisanje nije uspjelo');
        await loadShipments();
        if (editingRow === Number(button.dataset.deleteRow)) {
          document.getElementById('clearForm').click();
        }
        statusElement.textContent = 'Pošiljka je obrisana.';
        showInfo(`Pošiljka ${shipment['Broj posiljke'] || ''} je uspješno obrisana.`, 'Pošiljka obrisana');
      } catch (error) {
        statusElement.textContent = error.message;
        showInfo(error.message, 'Greška pri brisanju');
      }
    });
  });
}

function escapeHtml(value) {
  const element = document.createElement('span');
  element.textContent = String(value);
  return element.innerHTML;
}

async function startCamera() {
  if (!window.Html5Qrcode) {
    statusElement.textContent = 'QR biblioteka nije učitana.';
    return;
  }

  try {
    scanner = scanner || new Html5Qrcode('reader');
    await scanner.start(
      { facingMode: 'environment' },
      { fps: 10, qrbox: { width: 250, height: 250 } },
      async decodedText => {
        if (decodedText === lastScanned) return;
        lastScanned = decodedText;
        const shipment = parseShipment(decodedText);
        fillForm(shipment);
        statusElement.textContent = 'QR je očitan. Provjerite ili izmijenite podatke, pa kliknite „Upiši u tabelu“.';
        setTimeout(() => { lastScanned = ''; }, 2500);
      }
    );
    statusElement.textContent = 'Kamera je uključena.';
  } catch (error) {
    statusElement.textContent = `Kamera nije dostupna: ${error.message || error}`;
  }
}

async function stopCamera() {
  if (!scanner) return;
  try {
    await scanner.stop();
    statusElement.textContent = 'Kamera je zaustavljena.';
  } catch {
    statusElement.textContent = 'Kamera nije mogla biti zaustavljena.';
  }
}

form.addEventListener('submit', async event => {
  event.preventDefault();
  const payload = {
    Prevoznik: form.elements['Prevoznik'].value.trim(),
    Posiljka: form.elements['Posiljka'].value.trim(),
    'Broj posiljke': form.elements['Broj posiljke'].value.trim(),
    'Broj koleta': Number(form.elements['Broj koleta'].value),
    Tezina: form.elements['Tezina'].value.trim(),
    Destinacija: form.elements['Destinacija'].value.trim()
  };

  if (editingRow === null) {
    payload.SkeniranoUTC = formatSkenirano(new Date());
  }

  statusElement.textContent = editingRow ? 'Spremam izmjene...' : 'Upisujem pošiljku...';
  try {
    const isUpdate = editingRow !== null;
    const endpoint = isUpdate ? `/api/records/${editingRow}` : '/api/records';
    const response = await fetch(endpoint, {
      method: 'POST', headers: apiHeaders(), body: JSON.stringify(payload)
    });
    const result = await response.json();
    if (!response.ok) throw new Error(result.error || 'Neuspješan upis');
    await loadShipments();
    form.reset();
    statusElement.textContent = isUpdate
      ? `Izmjene su spremljene u red ${editingRow}.`
      : `Pošiljka je spremljena u red ${result.row}.`;
    showInfo(
      isUpdate
        ? `Podaci pošiljke su uspješno izmijenjeni u postojeći red ${editingRow}.`
        : `Pošiljka je uspješno spremljena u red ${result.row}.`,
      isUpdate ? 'Izmjena uspješna' : 'Pošiljka spremljena'
    );
    editingRow = null;
    form.querySelector('button[type="submit"]').textContent = 'Upiši u tabelu';
  } catch (error) {
    statusElement.textContent = error.message;
    showInfo(error.message, 'Greška pri spremanju');
  }
});

document.getElementById('clearForm').addEventListener('click', () => {
  form.reset();
  editingRow = null;
  form.querySelector('button[type="submit"]').textContent = 'Upiši u tabelu';
  statusElement.textContent = 'Forma je spremna za novu pošiljku.';
});

document.getElementById('startCamera').addEventListener('click', startCamera);
document.getElementById('stopCamera').addEventListener('click', stopCamera);

document.getElementById('download').addEventListener('click', async () => {
  statusElement.textContent = 'Pripremam Excel fajl...';
  try {
    const response = await fetch('/api/records/download', { method: 'POST', headers: apiHeaders() });
    if (!response.ok) throw new Error('Preuzimanje nije dozvoljeno ili je došlo do greške.');
    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = 'records.xlsx';
    link.click();
    URL.revokeObjectURL(url);
    statusElement.textContent = 'Kamera je zaustavljena.';
    showInfo('Excel tabela je uspješno izvezena i preuzeta.', 'Excel izvezen');
  } catch (error) {
    statusElement.textContent = error.message;
    showInfo(error.message, 'Greška pri exportu');
  }
});

document.getElementById('clear').addEventListener('click', async () => {
  if (!confirm('Obrisati cijelu Excel tabelu?')) return;
  statusElement.textContent = 'Brišem Excel tabelu...';
  try {
    const response = await fetch('/api/records/clear', { method: 'POST', headers: apiHeaders() });
    const result = await response.json();
    if (!response.ok) throw new Error(result.error || 'Brisanje nije uspjelo');
    shipments = [];
    renderTable();
    statusElement.textContent = result.message;
    showInfo(result.message, 'Tabela obrisana');
  } catch (error) {
    statusElement.textContent = error.message;
    showInfo(error.message, 'Greška pri brisanju tabele');
  }
});

function formatSkenirano(value) {
  if (!value) return '';

  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return String(value);

  const pad = number => String(number).padStart(2, '0');
  return `${pad(date.getDate())}/${pad(date.getMonth() + 1)}/${date.getFullYear()} ${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

const infoDialog = document.getElementById('infoDialog');
const dialogTitle = document.getElementById('dialogTitle');
const dialogMessage = document.getElementById('dialogMessage');

document.getElementById('dialogClose').addEventListener('click', () => infoDialog.close());

function showInfo(message, title = 'Informacija') {
  dialogTitle.textContent = title;
  dialogMessage.textContent = message;
  infoDialog.showModal();
}

loadShipments();
