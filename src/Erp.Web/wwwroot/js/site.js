// Small enhancements. The line editor of orders is the only part that needs JavaScript.

document.querySelector('.menu-toggle')?.addEventListener('click', ({ currentTarget }) => {
    const open = document.getElementById('menu').classList.toggle('open');
    currentTarget.setAttribute('aria-expanded', open);
});

document.addEventListener('submit', event => {
    const form = event.target;
    const message = event.submitter?.dataset.confirm ?? form.dataset.confirm;
    if (message && !confirm(message)) return event.preventDefault();
    // A double click must not book something twice. Downloads leave the page open, so they stay usable.
    if (form.method !== 'post' || 'download' in form.dataset) return;
    if (form.dataset.sent) return event.preventDefault();
    form.dataset.sent = 'yes';
});
// The page may come back from the browser's cache with the Back button.
addEventListener('pageshow', () => {
    for (const form of document.querySelectorAll('form[data-sent]')) delete form.dataset.sent;
});

// Filters apply as soon as a drop-down changes.
for (const form of document.querySelectorAll('form[data-autosubmit]')) {
    form.addEventListener('change', event => {
        if (event.target.matches('select')) form.requestSubmit();
    });
}

document.querySelector('[data-print]')?.addEventListener('click', () => print());

document.querySelector('[data-check-all]')?.addEventListener('change', ({ currentTarget }) => {
    for (const box of document.querySelectorAll('tbody input[type=checkbox]:not(:disabled)')) box.checked = currentTarget.checked;
});

document.querySelector('[data-receive-all]')?.addEventListener('click', () => {
    for (const input of document.querySelectorAll('.receive input[max]')) input.value = input.max;
});

const editor = document.getElementById('line-editor');
if (editor) setUpLineEditor(editor);

function setUpLineEditor(editor) {
    const body = editor.querySelector('tbody');
    const template = document.getElementById('line-template');
    const warehouse = document.getElementById('WarehouseId');
    const { currency } = editor.dataset;
    let next = body.rows.length;

    const number = input => Number(input?.value) || 0;
    // Tiny nudge so that values like 1.005 round up, as they do on the server.
    const round = value => Math.round((value + 1e-9) * 100) / 100;
    const money = value => currency + value.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    const show = (name, value) => {
        const cell = editor.querySelector(`[data-sum=${name}]`);
        if (cell) cell.textContent = money(value);
    };

    // A preview; the server calculates the real figures.
    const update = () => {
        let net = 0, tax = 0;
        for (const row of body.rows) {
            const option = row.querySelector('select').selectedOptions[0];
            const quantity = number(row.querySelector('[data-quantity]'));
            const line = round(quantity * number(row.querySelector('[data-unit-price]')) * (1 - number(row.querySelector('[data-discount]')) / 100));
            net += line;
            tax += round(line * (Number(option?.dataset.tax) || 0) / 100);
            row.querySelector('[data-line-total]').textContent = option?.value ? money(line) : '';

            const stock = row.querySelector('[data-availability]');
            if (!option?.value || !warehouse.value) {
                stock.textContent = '';
                continue;
            }
            const available = JSON.parse(option.dataset.stock)[warehouse.value] ?? 0;
            stock.textContent = `${available.toLocaleString('en-US')} available`;
            stock.classList.toggle('text-bad', 'sale' in editor.dataset && quantity > available);
        }
        show('net', net);
        show('tax', tax);
        show('total', net + tax);
    };

    const addRow = () => {
        const html = template.innerHTML.replaceAll('__index__', next++);
        body.insertAdjacentHTML('beforeend', html);
        update();
        return body.rows[body.rows.length - 1];
    };

    editor.querySelector('[data-add-line]').addEventListener('click', () => addRow().querySelector('select').focus());
    body.addEventListener('click', event => {
        if (!event.target.closest('[data-remove-line]')) return;
        event.target.closest('tr').remove();
        if (body.rows.length === 0) addRow();
        update();
    });
    body.addEventListener('change', event => {
        if (!event.target.matches('select')) return;
        const row = event.target.closest('tr');
        row.querySelector('[data-unit-price]').value = event.target.selectedOptions[0].dataset.price ?? '';
        const quantity = row.querySelector('[data-quantity]');
        if (!quantity.value) quantity.value = 1;
        update();
    });
    body.addEventListener('input', update);
    warehouse.addEventListener('change', update);
    update();
}
