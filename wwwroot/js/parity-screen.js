(function () {
  'use strict';

  const KEY = 'demo-htc';
  let TOKEN = null;

  (function patchFetch() {
    if (window.__htcFetchPatched) return;
    window.__htcFetchPatched = true;
    const orig = window.fetch.bind(window);
    window.fetch = function (u, o) {
      const s = typeof u === 'string' ? u : (u && u.url) || '';
      if (s.startsWith('/') || s.startsWith(location.origin)) {
        o = Object.assign({ credentials: 'include' }, o || {});
        if (o.headers && typeof o.headers === 'object' && !(o.headers instanceof Headers)) {
          const h = Object.assign({}, o.headers);
          if (/^Bearer\s*(null|undefined|__cookie__)?\s*$/i.test(String(h.Authorization || ''))) {
            delete h.Authorization;
          }
          o.headers = h;
        }
      }
      return orig(u, o);
    };
  })();

  async function resolveToken() {
    if (TOKEN && TOKEN !== '__cookie__') return TOKEN;
    try {
      const qp = new URLSearchParams(location.search).get('token');
      if (qp && qp !== '__cookie__') { TOKEN = qp; return TOKEN; }
      const cached = localStorage.getItem('minihtc_token');
      if (cached && cached !== '__cookie__') { TOKEN = cached; return TOKEN; }
    } catch (_) {}
    return null;
  }

  async function buildHeaders(extra) {
    const t = await resolveToken();
    const h = Object.assign({ 'X-Api-Key': KEY, 'Content-Type': 'application/json' }, extra || {});
    if (t) h.Authorization = 'Bearer ' + t;
    return h;
  }

  function esc(v) {
    if (v === null || v === undefined) return '';
    return String(v)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function getCI(obj, key) {
    if (!obj || !key) return '';
    if (obj[key] !== undefined && obj[key] !== null) return obj[key];
    const low = key.toLowerCase();
    for (const k of Object.keys(obj)) {
      if (k.toLowerCase() === low && obj[k] !== undefined && obj[k] !== null) return obj[k];
    }
    return '';
  }

  function formatCell(col, val) {
    if (val === null || val === undefined || val === '') return '<span style="color:#94a3b8">—</span>';
    const c = col.toLowerCase();
    const s = String(val);
    if (c === 'flagactive' || c.startsWith('flag')) {
      return s === '1' || s === 'true'
        ? '<span class="pill ok">Hiệu lực (1)</span>'
        : '<span class="pill off">Ngưng (0)</span>';
    }
    if (c.includes('status')) {
      const cls = (s === 'A' || s === 'A1' || s === 'A2' || s === 'F' || s === 'Approved' || s === '1') ? 'ok'
        : (s === 'R' || s === 'C' || s === '0' || s === 'Rejected') ? 'off' : 'warn';
      return '<span class="pill ' + cls + '">' + esc(s) + '</span>';
    }
    if (typeof val === 'number' && (c.includes('amount') || c.includes('price') || c.includes('cost') || c.includes('total') || c.includes('fee'))) {
      return '<span class="mono">' + val.toLocaleString('vi-VN') + '</span>';
    }
    if (c.endsWith('code') || c.endsWith('no') || c === 'vin' || c.endsWith('id')) {
      return '<span class="mono">' + esc(s) + '</span>';
    }
    return esc(s);
  }

  function guessInputType(col) {
    const c = col.toLowerCase();
    if (c === 'flagactive' || c.startsWith('flag')) return 'flag';
    if (c.includes('qty') || c.includes('quantity') || c.includes('amount') || c.includes('price') || c.includes('cost') || c.includes('fee') || c.includes('rate')) return 'number';
    if (c.endsWith('date') || c.endsWith('dtime') || c.endsWith('datetime')) return 'date';
    return 'text';
  }

  function downloadBlob(blob, fallbackName) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = fallbackName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
  }

  function boot() {
    const meta = window.__SCREEN_META__;
    const root = document.getElementById('parity-app');
    if (!meta || !root) return;

    const state = {
      q: '',
      page: 1,
      pageSize: 15,
      total: 0,
      totalPages: 1,
      columns: Array.isArray(meta.columns) && meta.columns.length ? meta.columns : ['Code', 'Name', 'Status', 'FlagActive'],
      items: [],
      loading: false,
      flash: null,
      modal: null // { mode: 'create' | 'edit', id?: number, values: {} }
    };

    let searchTimer = null;

    async function load() {
      state.loading = true;
      render();
      try {
        const qs = new URLSearchParams({
          q: state.q,
          page: String(state.page),
          pageSize: String(state.pageSize)
        });
        const r = await fetch('/api/parity/' + encodeURIComponent(meta.screenCode) + '?' + qs.toString(), {
          headers: await buildHeaders()
        });
        const j = await r.json();
        if (!r.ok) throw new Error(j.error || ('HTTP ' + r.status));
        if (Array.isArray(j.columns) && j.columns.length) state.columns = j.columns;
        state.items = j.items || [];
        state.total = j.total || 0;
        state.page = j.page || 1;
        state.totalPages = j.totalPages || 1;
      } catch (e) {
        state.flash = { ok: false, text: 'Lỗi tải dữ liệu: ' + (e.message || 'Không rõ') };
      } finally {
        state.loading = false;
        render();
      }
    }

    async function saveRecord(values) {
      try {
        const isEdit = state.modal && state.modal.mode === 'edit';
        const url = isEdit
          ? '/api/parity/' + encodeURIComponent(meta.screenCode) + '/' + state.modal.id
          : '/api/parity/' + encodeURIComponent(meta.screenCode);
        const r = await fetch(url, {
          method: isEdit ? 'PUT' : 'POST',
          headers: await buildHeaders(),
          body: JSON.stringify({ data: values })
        });
        const j = await r.json();
        if (!r.ok) throw new Error(j.error || ('HTTP ' + r.status));
        state.modal = null;
        state.flash = { ok: true, text: isEdit ? 'Đã cập nhật bản ghi #' + j.id : 'Đã thêm mới bản ghi #' + j.id };
        await load();
      } catch (e) {
        state.flash = { ok: false, text: 'Không thể lưu: ' + (e.message || 'Lỗi') };
        render();
      }
    }

    async function deleteRecord(id) {
      if (!confirm('Xác nhận xóa bản ghi #' + id + '?')) return;
      try {
        const r = await fetch('/api/parity/' + encodeURIComponent(meta.screenCode) + '/' + id, {
          method: 'DELETE',
          headers: await buildHeaders()
        });
        const j = await r.json();
        if (!r.ok) throw new Error(j.error || ('HTTP ' + r.status));
        state.flash = { ok: true, text: 'Đã xóa bản ghi #' + id };
        await load();
      } catch (e) {
        state.flash = { ok: false, text: 'Không thể xóa: ' + (e.message || 'Lỗi') };
        render();
      }
    }

    async function exportData(kind) {
      try {
        const cols = state.columns.slice(0, 50);
        const rows = state.items.map(item => cols.map(c => {
          const v = getCI(item.data, c);
          return v === null || v === undefined ? '' : String(v);
        }));
        const endpoint = kind === 'xlsx' ? '/api/export/table.xlsx' : '/api/export/table.pdf';
        const r = await fetch(endpoint, {
          method: 'POST',
          headers: await buildHeaders(),
          body: JSON.stringify({
            title: meta.title || meta.screenCode,
            subtitle: 'Bảng dữ liệu: ' + (meta.tableName || meta.screenCode) + ' — Tổng ' + state.total + ' dòng',
            sheetName: meta.screenCode,
            columns: cols,
            rows: rows.length ? rows : [cols.map(() => '—')],
            landscape: cols.length > 6
          })
        });
        if (!r.ok) {
          const err = await r.json().catch(() => ({}));
          throw new Error(err.error || ('HTTP ' + r.status));
        }
        const blob = await r.blob();
        downloadBlob(blob, meta.screenCode + (kind === 'xlsx' ? '.xlsx' : '.pdf'));
        state.flash = { ok: true, text: 'Đã kết xuất ' + (kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)') + ' thành công.' };
        render();
      } catch (e) {
        state.flash = { ok: false, text: 'Lỗi kết xuất: ' + (e.message || 'Không rõ') };
        render();
      }
    }

    function openModal(mode, row) {
      const vals = {};
      for (const col of state.columns) {
        if (mode === 'edit' && row) {
          vals[col] = getCI(row.data, col);
        } else {
          vals[col] = guessInputType(col) === 'flag' ? '1' : '';
        }
      }
      state.modal = { mode, id: row ? row.id : null, values: vals };
      render();
    }

    function render() {
      const cols = state.columns;
      const headHtml = '<tr><th style="width:52px">ID</th>' +
        cols.map(c => '<th>' + esc(c) + '</th>').join('') +
        '<th style="width:128px;text-align:right">Thao tác</th></tr>';

      const bodyHtml = state.loading && state.items.length === 0
        ? '<tr><td colspan="' + (cols.length + 2) + '" style="text-align:center;padding:24px;color:#64748b">Đang tải dữ liệu...</td></tr>'
        : state.items.length === 0
          ? '<tr><td colspan="' + (cols.length + 2) + '" style="text-align:center;padding:24px;color:#64748b">Không có bản ghi nào phù hợp.</td></tr>'
          : state.items.map(item => {
              const tds = cols.map(c => '<td title="' + esc(getCI(item.data, c)) + '">' + formatCell(c, getCI(item.data, c)) + '</td>').join('');
              return '<tr>' +
                '<td class="mono" style="color:#64748b">#' + item.id + '</td>' +
                tds +
                '<td style="text-align:right;white-space:nowrap">' +
                  '<button type="button" class="btn xs" data-edit="' + item.id + '">Sửa</button> ' +
                  '<button type="button" class="btn xs danger" data-del="' + item.id + '">Xóa</button>' +
                '</td></tr>';
            }).join('');

      const modalHtml = state.modal ? (
        '<div class="modal-backdrop" id="parity-modal-bg">' +
          '<div class="modal-box">' +
            '<div class="modal-head">' +
              '<h2>' + (state.modal.mode === 'edit' ? 'Cập nhật bản ghi #' + state.modal.id : 'Thêm mới bản ghi') + ' — ' + esc(meta.tableName || meta.screenCode) + '</h2>' +
              '<button type="button" class="btn xs" id="parity-modal-close">✕</button>' +
            '</div>' +
            '<form id="parity-modal-form">' +
              '<div class="modal-body">' +
                '<div class="form-grid">' +
                  cols.map(c => {
                    const typ = guessInputType(c);
                    const val = state.modal.values[c] ?? '';
                    if (typ === 'flag') {
                      return '<div class="form-field"><label>' + esc(c) + '</label>' +
                        '<select name="' + esc(c) + '">' +
                          '<option value="1"' + (String(val) === '1' ? ' selected' : '') + '>1 — Hiệu lực</option>' +
                          '<option value="0"' + (String(val) === '0' ? ' selected' : '') + '>0 — Ngưng</option>' +
                        '</select></div>';
                    }
                    return '<div class="form-field"><label>' + esc(c) + '</label>' +
                      '<input type="' + (typ === 'number' ? 'number' : typ === 'date' ? 'date' : 'text') + '" step="any" name="' + esc(c) + '" value="' + esc(val) + '"></div>';
                  }).join('') +
                '</div>' +
              '</div>' +
              '<div class="modal-foot">' +
                '<button type="button" class="btn" id="parity-modal-cancel">Hủy</button>' +
                '<button type="submit" class="btn primary">Lưu bản ghi</button>' +
              '</div>' +
            '</form>' +
          '</div>' +
        '</div>'
      ) : '';

      root.innerHTML =
        '<div class="kpi-grid">' +
          '<div class="kpi-card"><div class="kpi-label">Tổng bản ghi</div><div class="kpi-value">' + state.total.toLocaleString('vi-VN') + '</div><div class="kpi-sub">Lưu trữ bền vững trong DB</div></div>' +
          '<div class="kpi-card"><div class="kpi-label">Đang hiển thị</div><div class="kpi-value">' + state.items.length + '</div><div class="kpi-sub">Trang ' + state.page + ' / ' + state.totalPages + '</div></div>' +
          '<div class="kpi-card"><div class="kpi-label">Bảng dữ liệu</div><div class="kpi-value" style="font-size:15px">' + esc(meta.tableName || 'ParityRecord') + '</div><div class="kpi-sub">' + esc(meta.moduleLabel || 'Nghiệp vụ') + '</div></div>' +
          '<div class="kpi-card"><div class="kpi-label">Số cột chuẩn</div><div class="kpi-value">' + cols.length + '</div><div class="kpi-sub">Đầy đủ trường nghiệp vụ</div></div>' +
        '</div>' +
        (state.flash ? '<div class="flash ' + (state.flash.ok ? 'ok' : 'err') + '">' + esc(state.flash.text) + '</div>' : '') +
        '<div class="card">' +
          '<div class="toolbar">' +
            '<div class="toolbar-left">' +
              '<input class="search-input" id="parity-q" placeholder="Tìm kiếm trên mọi cột..." value="' + esc(state.q) + '">' +
              '<select id="parity-ps">' +
                '<option value="15"' + (state.pageSize === 15 ? ' selected' : '') + '>15 dòng/trang</option>' +
                '<option value="25"' + (state.pageSize === 25 ? ' selected' : '') + '>25 dòng/trang</option>' +
                '<option value="50"' + (state.pageSize === 50 ? ' selected' : '') + '>50 dòng/trang</option>' +
              '</select>' +
              '<button type="button" class="btn" id="parity-refresh">Làm mới</button>' +
            '</div>' +
            '<div class="toolbar-right">' +
              '<button type="button" class="btn primary" id="parity-add">+ Thêm mới</button>' +
              '<button type="button" class="btn success" id="parity-xlsx">Xuất Excel (.xlsx)</button>' +
              '<button type="button" class="btn" id="parity-pdf">In / Tải PDF</button>' +
            '</div>' +
          '</div>' +
          '<div class="table-wrap"><table class="parity-table"><thead>' + headHtml + '</thead><tbody>' + bodyHtml + '</tbody></table></div>' +
          '<div class="pager">' +
            '<span>Tổng <b>' + state.total + '</b> bản ghi · Trang <b>' + state.page + '</b>/' + state.totalPages + '</span>' +
            '<div class="pager-btns">' +
              '<button type="button" class="btn xs" id="parity-prev"' + (state.page <= 1 ? ' disabled' : '') + '>← Trước</button>' +
              '<button type="button" class="btn xs" id="parity-next"' + (state.page >= state.totalPages ? ' disabled' : '') + '>Sau →</button>' +
            '</div>' +
          '</div>' +
        '</div>' +
        modalHtml;

      const qInput = document.getElementById('parity-q');
      if (qInput) {
        qInput.oninput = function () {
          state.q = qInput.value;
          state.page = 1;
          clearTimeout(searchTimer);
          searchTimer = setTimeout(load, 260);
        };
        qInput.onkeydown = function (e) {
          if (e.key === 'Enter') { clearTimeout(searchTimer); state.page = 1; load(); }
        };
      }

      const psSel = document.getElementById('parity-ps');
      if (psSel) psSel.onchange = function () { state.pageSize = Number(psSel.value) || 15; state.page = 1; load(); };

      const btnRef = document.getElementById('parity-refresh');
      if (btnRef) btnRef.onclick = load;

      const btnAdd = document.getElementById('parity-add');
      if (btnAdd) btnAdd.onclick = () => openModal('create', null);

      const btnXlsx = document.getElementById('parity-xlsx');
      if (btnXlsx) btnXlsx.onclick = () => exportData('xlsx');

      const btnPdf = document.getElementById('parity-pdf');
      if (btnPdf) btnPdf.onclick = () => exportData('pdf');

      const btnPrev = document.getElementById('parity-prev');
      if (btnPrev) btnPrev.onclick = () => { if (state.page > 1) { state.page--; load(); } };

      const btnNext = document.getElementById('parity-next');
      if (btnNext) btnNext.onclick = () => { if (state.page < state.totalPages) { state.page++; load(); } };

      root.querySelectorAll('[data-edit]').forEach(btn => {
        btn.onclick = () => {
          const id = Number(btn.getAttribute('data-edit'));
          const row = state.items.find(x => x.id === id);
          if (row) openModal('edit', row);
        };
      });

      root.querySelectorAll('[data-del]').forEach(btn => {
        btn.onclick = () => deleteRecord(Number(btn.getAttribute('data-del')));
      });

      const closeBtn = document.getElementById('parity-modal-close');
      const cancelBtn = document.getElementById('parity-modal-cancel');
      if (closeBtn) closeBtn.onclick = () => { state.modal = null; render(); };
      if (cancelBtn) cancelBtn.onclick = () => { state.modal = null; render(); };

      const form = document.getElementById('parity-modal-form');
      if (form) {
        form.onsubmit = function (e) {
          e.preventDefault();
          const fd = new FormData(form);
          const payload = {};
          for (const c of state.columns) {
            const raw = fd.get(c);
            payload[c] = raw === null ? '' : String(raw);
          }
          saveRecord(payload);
        };
      }
    }

    load();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
