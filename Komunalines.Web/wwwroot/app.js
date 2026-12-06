'use strict';
// All database operations go through the C# API. User text is rendered with textContent, not HTML.
const $ = s => document.querySelector(s);
const main = $('#main'), modal = $('#modal');
let user = null, pageVersion = 0, toastTimer, modalVersion = 0, modalBusy = false, stream = null;
const isStaff = () => ['Admin', 'Manager'].includes(user?.role);
const roleNames = {
    Guest: 'Svečias',
    Customer: 'Klientas',
    Manager: 'Vadybininkas',
    Admin: 'Administratorius'
};
const statuses = {
    Pending: 'Laukiama',
    Confirmed: 'Patvirtintas',
    InProgress: 'Vykdomas',
    Completed: 'Įvykdytas',
    Cancelled: 'Atšauktas',
    Rejected: 'Atmestas',
    Accepted: 'Priimtas',
    Open: 'Nagrinėjamas',
    Resolved: 'Išnagrinėtas',
    Sending: 'Siunčiama',
    Sent: 'Išsiųsta',
    NeedsReview: 'Reikia patikros'
};
const money = n => new Intl.NumberFormat(
    'lt-LT',
    {
        style: 'currency',
        currency: 'EUR'
    }
).format(Number(n));
// DOM elementų kūrimas: naudotojų tekstas įrašomas per textContent.
function el(tag, cls = '', text) {
    const e = document.createElement(tag);
    if (cls)
        e.className = cls;
    if (text !== undefined)
        e.textContent = String(text);
    return e;
}
// Prideda elementus prie tėvinio DOM elemento.
function add(parent, ...children) {
    parent.append(...children.filter(Boolean));
    return parent;
}
// Mygtukas ir jo paspaudimo funkcija; klaidos rodomos pranešime.
function button(text, fn, cls = '') {
    const b = el('button', cls, text);
    b.type = 'button';
    b.addEventListener('click', () => Promise.resolve().then(fn).catch(e => notify(e.message, true)));
    return b;
}
function actionRow(...children) {
    return add(el('div', 'actions'), ...children);
}
// Trumpas informacinis arba klaidos pranešimas.
function notify(text, error = false) {
    const t = $('#toast');
    t.textContent = text;
    t.className = error ? 'error-toast' : '';
    t.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.hidden = true, 5500);
}
// Siunčia GET arba POST užklausą C# API ir apdoroja JSON atsakymą.
async function api(path, body) {
    const options = {
        credentials: 'same-origin',
        headers: {
            'X-Portal-Request': '1'
        }
    };
    if (body !== undefined) {
        options.method = 'POST';
        options.headers['Content-Type'] = 'application/json';
        options.body = JSON.stringify(body);
    }
    const r = await fetch('/api' + path, options);
    const text = await r.text();
    let data = null;
    try {
        data = text ? JSON.parse(text) : null;
    }
    catch {
    }
    if (!r.ok)
        throw Error(data?.error || ({
            401: 'Prisijunkite prie paskyros.',
            403: 'Neturite prieigos.',
            400: 'Neteisingi duomenys.',
            409: 'Duomenų konfliktas.',
            429: 'Per daug bandymų. Bandykite po minutės.'
        }[r.status] || 'Serverio klaida: ' + r.status));
    return data;
}
const go = page => {
    if (location.hash === '#' + page)
        render();
    else
        location.hash = page;
};
function head(title, subtitle, ...actions) {
    return add(el('div', 'page-head'), add(el('div'), el('h1', '', title), el('p', 'muted', subtitle)), actionRow(...actions));
}
function panel(title, ...children) {
    return add(el('section', 'panel'), el('h2', '', title), ...children);
}
function metric(label, value) {
    return add(el('div', 'metric'), el('div', 'muted', label), el('div', 'value', value));
}
function dateLocal(d = new Date()) {
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
function previousMonth() {
    const d = new Date();
    d.setDate(1);
    d.setMonth(d.getMonth() - 1);
    return dateLocal(d).slice(0, 7);
}
function field(name, label, type = 'text', extra = {}) {
    return {
        name,
        label,
        type,
        ...extra
    };
}
const area = (n, l, extra = {}) => field(n, l, 'textarea', extra);
const num = (n, l, extra = {}) => field(n, l, 'number', extra);
const choice = (n, l, options, extra = {}) => field(
    n,
    l,
    'select',
    {
        options,
        ...extra
    }
);
// Sukuria bendrą dialogo formą iš laukų aprašų ir vykdo pateikimo funkciją.
function form(title, fields, submit, handler, preview = null) {
    const version = ++modalVersion;
    modalBusy = false;
    $('#close-modal').disabled = false;
    $('#modal-title').textContent = title;
    const body = $('#modal-body');
    body.replaceChildren();
    const f = el('form');
    const controls = {};
    for (const item of fields) {
        const label = el('label', '', item.label);
        let input;
        if (item.type === 'select') {
            input = el('select');
            for (const opt of item.options) {
                const v = Array.isArray(opt) ? opt[0] : opt;
                const o = el('option', '', Array.isArray(opt) ? opt[1] : opt);
                o.value = v;
                input.append(o);
            }
        }
        else if (item.type === 'textarea')
            input = el('textarea');
        else {
            input = el('input');
            input.type = item.type;
        }
        input.name = item.name;
        input.required = item.required !== false;
        if (['text', 'textarea', 'password', 'email'].includes(item.type))
            input.maxLength = item.type === 'password' ? 128 : item.type === 'email' ? 254 : 4000;
        if (item.value !== undefined)
            input.value = item.value;
        for (const k of ['min', 'max', 'step', 'minLength', 'maxLength', 'autocomplete', 'placeholder'])
            if (item[k] !== undefined)
                input[k] = item[k];
        controls[item.name] = input;
        label.append(input);
        f.append(label);
    }
    if (preview) {
        const out = el('output', 'quote-total');
        out.setAttribute('aria-live', 'polite');
        const update = () => {
            out.textContent = preview(controls);
        };
        f.addEventListener('input', update);
        update();
        f.append(out);
    }
    const err = el('p', 'error');
    err.setAttribute('role', 'alert');
    const save = el('button', '', submit);
    save.type = 'submit';
    const cancel = button('Atšaukti', () => modal.close(), 'quiet');
    f.append(err, actionRow(save, cancel));
    body.append(f);
    f.addEventListener(
        'submit',
        async (e) => {
            e.preventDefault();
            if (modalBusy)
                return;
            modalBusy = true;
            save.disabled = cancel.disabled = $('#close-modal').disabled = true;
            err.textContent = '';
            try {
                const values = {};
                for (const item of fields)
                    values[item.name] = item.type === 'number' ? Number(controls[item.name].value) : controls[item.name].value;
                await handler(values);
                if (version === modalVersion && modal.open)
                    modal.close();
            }
            catch (e) {
                if (version === modalVersion)
                    err.textContent = e.message;
            }
            finally {
                if (version === modalVersion) {
                    modalBusy = false;
                    save.disabled = cancel.disabled = $('#close-modal').disabled = false;
                }
            }
        }
    );
    if (!modal.open)
        modal.showModal();
}
// Atidaro dialogą su jau paruoštu turiniu.
function viewDialog(title, content) {
    if (modalBusy)
        return;
    ++modalVersion;
    $('#modal-title').textContent = title;
    $('#modal-body').replaceChildren(content);
    if (!modal.open)
        modal.showModal();
}
$('#close-modal').addEventListener(
    'click',
    () => {
        if (!modalBusy)
            modal.close();
    }
);
modal.addEventListener(
    'cancel',
    e => {
        if (modalBusy)
            e.preventDefault();
    }
);
modal.addEventListener(
    'close',
    () => {
        if (!modal.open) {
            ++modalVersion;
            modalBusy = false;
            $('#close-modal').disabled = false;
        }
    }
);
// Bendra duomenų lentelė: filtravimas, rikiavimas, puslapiai ir veiksmai.
function table(rows, actions = null, filter = true) {
    if (!rows.length)
        return el('div', 'empty', 'Įrašų dar nėra.');
    const cols = Object.keys(rows[0]);
    const office = isStaff();
    const box = el('div', 'data-sheet');
    let sort = '', dir = 1, query = '', page = 0;
    const pageSize = 20;
    const tbody = el('tbody');
    const header = el('tr');
    if (office)
        header.append(el('th', 'row-index', '#'));
    for (const c of cols) {
        header.append(add(
            el('th'),
            button(
                c + ' ↕',
                () => {
                    dir = sort === c ? -dir : 1;
                    sort = c;
                    page = 0;
                    draw();
                }
            )
        ));
    }
    if (actions)
        header.append(el('th', '', 'Veiksmai'));
    const tbl = add(el('table'), add(el('thead'), header), tbody);
    const search = el('input');
    search.placeholder = 'Ieškoti pagal ID ar kitus duomenis';
    search.type = 'search';
    search.setAttribute('aria-label', 'Filtruoti lentelę');
    search.addEventListener(
        'input',
        () => {
            query = search.value.toLocaleLowerCase('lt');
            page = 0;
            draw();
        }
    );
    if (filter)
        box.append(add(el('div', 'toolbar'), search));
    const wrap = add(el('div', 'table-wrap'), tbl);
    wrap.tabIndex = 0;
    wrap.setAttribute('role', 'region');
    wrap.setAttribute('aria-label', 'Duomenų lentelė, slinkite horizontaliai');
    box.append(wrap);
    const counter = el('span', 'muted');
    const prev = button(
        '←',
        () => {
            page--;
            draw();
        },
        'quiet'
    ), next = button(
        '→',
        () => {
            page++;
            draw();
        },
        'quiet'
    );
    box.append(add(el('div', 'pagination'), prev, counter, next));
    function draw() {
        tbody.replaceChildren();
        let visible = rows.filter(r => Object.values(r).some(v => String(v ?? '').toLocaleLowerCase('lt').includes(query)) || String(statuses[r.Būsena] ?? '').toLocaleLowerCase('lt').includes(query) || String(roleNames[r.Rolė] ?? '').toLocaleLowerCase('lt').includes(query));
        if (sort)
            visible.sort((a, b) => dir * (typeof a[sort] === 'number' && typeof b[sort] === 'number' ? a[sort] - b[sort] : String(a[sort] ?? '').localeCompare(
                String(b[sort] ?? ''),
                'lt',
                {
                    numeric: true
                }
            )));
        const maxPage = Math.max(0, Math.ceil(visible.length / pageSize) - 1);
        page = Math.max(0, Math.min(page, maxPage));
        prev.disabled = page === 0;
        next.disabled = page === maxPage;
        counter.textContent = `${page + 1} / ${maxPage + 1} · ${visible.length} įr.`;
        for (const r of visible.slice(page * pageSize, (page + 1) * pageSize)) {
            const tr = el('tr');
            if (office)
                tr.append(el('td', 'row-index', page * pageSize + tbody.children.length + 1));
            for (const c of cols) {
                const td = el('td');
                let v = r[c];
                if (c === 'Būsena' || c === 'Siuntimas') {
                    const color = ['Completed', 'Confirmed', 'Accepted'].includes(v) ? 'positive' : ['Cancelled', 'Rejected'].includes(v) ? 'negative' : v === 'Pending' ? 'pending' : '';
                    td.append(el('span', 'badge ' + color, statuses[v] || v));
                }
                else
                    td.textContent = c === 'Aktyvi' ? (v ? 'Taip' : 'Ne') : c === 'Rolė' ? roleNames[v] || v : ['Kaina', 'Suma', 'Pajamos', 'Išlaidos', 'Mokestis', 'Pelnas'].includes(c) ? money(v) : c === 'Tarifas' ? `${Number(v) * 100}%` : v ?? '—';
                tr.append(td);
            }
            if (actions)
                tr.append(add(el('td'), actionRow(...actions(r))));
            tbody.append(tr);
        }
        if (!visible.length) {
            const td = el('td', '', 'Nerasta atitinkančių įrašų.');
            td.colSpan = cols.length + (actions ? 1 : 0) + (office ? 1 : 0);
            tbody.append(add(el('tr'), td));
        }
    }
    draw();
    return box;
}
const menus = {
    home: ['⌂', 'Pradžia'],
    services: ['▦', 'Paslaugos'],
    prices: ['€', 'Kainoraštis'],
    orders: ['≡', 'Užsakymai'],
    messages: ['✉', 'Žinutės'],
    users: ['♙', 'Naudotojai'],
    proposals: ['＋', 'Pasiūlymai'],
    finance: ['▤', 'Finansai'],
    reviews: ['☆', 'Atsiliepimai'],
    complaints: ['!', 'Skundai'],
    audit: ['≡', 'Veiksmų istorija'],
    announcements: ['⚑', 'Skelbimai'],
    contacts: ['☎', 'Kontaktai'],
    about: ['ⓘ', 'Apie įmonę'],
    profile: ['⚙', 'Paskyra']
};
// Galimi meniu puslapiai pagal naudotojo rolę.
function pages() {
    const base = ['home', 'services', 'prices'];
    if (user?.role === 'Customer')
        base.push('orders', 'messages');
    if (user?.role === 'Manager')
        base.push('orders', 'users', 'proposals', 'messages', 'finance');
    if (user?.role === 'Admin')
        base.push('users', 'proposals', 'finance', 'complaints', 'audit');
    base.push('reviews', 'announcements', 'contacts', 'about');
    if (user)
        base.push('profile');
    return base;
}
// Atnaujina meniu, paskyros informaciją ir dizaino temą.
function navigation(page) {
    document.body.dataset.theme = isStaff() ? 'office' : 'public';
    document.body.dataset.role = user?.role || 'Guest';
    const workspace = $('#workspace-label');
    workspace.hidden = !isStaff();
    workspace.textContent = isStaff() ? roleNames[user.role] + ' · Darbo sritis' : '';
    $('#nav-title').textContent = isStaff() ? 'DARBO LAPAI' : 'SAVITARNA';
    document.title = menus[page][1] + ' | Komunalinės paslaugos';
    const nav = $('#nav');
    nav.replaceChildren();
    for (const id of pages()) {
        const [icon, label] = menus[id];
        const a = el('a', id === page ? 'active' : '');
        a.href = '#' + id;
        const mark = el('span', 'nav-icon', icon);
        mark.setAttribute('aria-hidden', 'true');
        add(a, mark, el('span', '', label));
        if (id === page)
            a.setAttribute('aria-current', 'page');
        nav.append(a);
    }
    const account = $('#account');
    account.replaceChildren();
    if (user) {
        account.append(
            add(el('div', 'account-name'), el('strong', '', user.name), el('small', '', roleNames[user.role])),
            button(
                'Atsijungti',
                async () => {
                    await api('/logout', {});
                    user = null;
                    go('home');
                },
                'quiet'
            )
        );
    }
    else
        account.append(button('Registracija', register, 'quiet'), button('Prisijungti', login));
}
// Prisijungimas ir pasirinkto užsakymo tęsimas, jei reikia.
function login(resume = null) {
    form(
        'Prisijungimas',
        [
            field(
                'email',
                'El. paštas',
                'email',
                {
                    autocomplete: 'username'
                }
            ),
            field(
                'password',
                'Slaptažodis',
                'password',
                {
                    autocomplete: 'current-password'
                }
            )
        ],
        'Prisijungti',
        async (v) => {
            user = await api('/login', v);
            notify('Prisijungta.');
            if (typeof resume === 'function' && user.role === 'Customer') {
                await render();
                await resume();
            }
            else
                go('home');
        }
    );
}
// Registracija ir prisijungimas prie naujos paskyros.
function register() {
    form(
        'Sukurti paskyrą',
        [
            field('name', 'Vardas'),
            field('email', 'El. paštas', 'email'),
            field(
                'password',
                'Slaptažodis',
                'password',
                {
                    minLength: 8,
                    autocomplete: 'new-password'
                }
            )
        ],
        'Registruotis',
        async (v) => {
            await api('/register', v);
            user = await api(
                '/login',
                {
                    email: v.email,
                    password: v.password
                }
            );
            notify('Paskyra sukurta.');
            go('home');
        }
    );
}
const serviceIcons = ['♧', '▤', '♲', '✦', '⚒', '☼', '⌂', '✓'];
// Užsakymo forma, kainos peržiūra ir pakartotinis patvirtinimas pasikeitus kainai.
async function order(s, draft = {}) {
    if (!user) {
        login(async () => {
            const fresh = (await api('/services')).find(x => x.Id === s.Id);
            if (!fresh) {
                notify('Paslauga nebepasiekiama.', true);
                if (modal.open)
                    modal.close();
                return;
            }
            await order(fresh);
        });
        return;
    }
    if (user.role !== 'Customer')
        return;
    form(
        'Užsakymas: ' + s.Paslauga,
        [
            num(
                'quantity',
                'Kiekis (' + s.Vienetas + ')',
                {
                    min: 1,
                    max: 1000000,
                    step: 1,
                    value: draft.quantity ?? 1
                }
            ),
            field(
                'address',
                'Paslaugos adresas',
                'text',
                {
                    maxLength: 300,
                    value: draft.address ?? ''
                }
            ),
            field(
                'date',
                'Pageidaujama data',
                'date',
                {
                    min: dateLocal(),
                    value: draft.date ?? dateLocal()
                }
            ),
            area(
                'notes',
                'Papildomos pastabos',
                {
                    required: false,
                    value: draft.notes ?? ''
                }
            )
        ],
        'Patvirtinti kainą ir užsakyti',
        async (v) => {
            try {
                await api(
                    '/orders',
                    {
                        ...v,
                        serviceId: s.Id,
                        expectedUnitPrice: s.Kaina
                    }
                );
            }
            catch (e) {
                if (e.message.toLocaleLowerCase('lt').includes('kaina pasikeitė')) {
                    const fresh = (await api('/services')).find(x => x.Id === s.Id);
                    if (fresh && fresh.Kaina !== s.Kaina) {
                        notify('Kaina pasikeitė. Patikrinkite naują sumą ir patvirtinkite.', true);
                        await order(fresh, v);
                        return;
                    }
                }
                throw e;
            }
            notify('Užsakymas pateiktas.');
            go('orders');
        },
        controls => `Vieneto kaina: ${money(s.Kaina)} · Bendra suma: ${money(Math.round(s.Kaina * 100) * Number(controls.quantity.value || 0) / 100)}`
    );
}
// Vadybininko paslaugos kainos ir sąlygų redagavimas.
function editService(s) {
    form(
        'Keisti paslaugą',
        [
            num(
                'price',
                'Vieneto kaina (€)',
                {
                    value: s.Kaina,
                    min: 0,
                    step: 0.01
                }
            ),
            area(
                'conditions',
                'Sąlygos',
                {
                    value: s.Sąlygos
                }
            )
        ],
        'Išsaugoti',
        async (v) => {
            await api('/services/' + s.Id, v);
            notify('Paslauga atnaujinta.');
            render();
        }
    );
}
// Paslaugos prieinamumo keitimas.
function toggleService(s) {
    form(
        s.Aktyvi ? 'Išjungti paslaugą' : 'Įjungti paslaugą',
        [choice('active', 'Prieinamumas', [[s.Aktyvi ? 'no' : 'yes', s.Aktyvi ? 'Išjungti' : 'Įjungti']])],
        'Patvirtinti',
        async (v) => {
            await api(
                '/services/' + s.Id + '/active',
                {
                    active: v.active === 'yes'
                }
            );
            notify('Prieinamumas atnaujintas.');
            render();
        }
    );
}
// Presentation only: role-specific layouts, local illustrations and familiar spreadsheet tables.
// Parenka paslaugos iliustraciją pagal pavadinimą.
function serviceImage(s) {
    const n = s.Paslauga.toLocaleLowerCase('lt');
    const image = n.includes('atliek') ? 'waste' : n.includes('mechanizm') ? 'equipment' : n.includes('biotualet') ? 'portable' : n.includes('tualet') ? 'cleaning' : n.includes('vej') || n.includes('šienav') ? 'garden' : n.includes('laiptin') ? 'stairs' : n.includes('apšviet') ? 'lighting' : n.includes('kapav') ? 'memorial' : 'general';
    const img = el('img', 'service-image');
    img.src = 'images/' + image + '.png';
    img.alt = '';
    img.loading = 'lazy';
    img.width = 640;
    img.height = 360;
    return img;
}
function serviceActions(r) {
    return [
        button('Redaguoti', () => editService(r), 'quiet'),
        button(r.Aktyvi ? 'Išjungti' : 'Įjungti', () => toggleService(r), 'quiet')
    ];
}
// Kliento paslaugų kortelės.
function serviceCards(services) {
    if (!services.length)
        return el('div', 'empty', 'Šiuo metu paslaugų nėra.');
    const cards = el('div', 'cards service-grid');
    for (const s of services) {
        const price = add(el('div', 'price'), el('strong', '', money(s.Kaina)), el('small', '', ' / ' + s.Vienetas));
        cards.append(add(
            el('article', 'service-card'),
            serviceImage(s),
            add(
                el('div', 'service-content'),
                el('span', 'service-kicker', 'KOMUNALINĖ PASLAUGA'),
                el('h3', '', s.Paslauga),
                el('p', 'service-description', s.Aprašymas),
                s.Sąlygos ? el('p', 'service-conditions', s.Sąlygos) : null,
                add(el('div', 'service-bottom'), price, button('Užsakyti', () => order(s)))
            )
        ));
    }
    return cards;
}
function quickLink(page, description) {
    const a = el('a', 'quick-link');
    a.href = '#' + page;
    return add(
        a,
        add(el('span', 'quick-text'), el('strong', '', menus[page][1]), el('small', '', description)),
        el('span', 'quick-arrow', '→')
    );
}
// Pradinis puslapis: klientų savitarna arba darbuotojų suvestinė.
async function home() {
    const s = await api('/services');
    const root = el('div', isStaff() ? 'office-home' : 'public-home');
    if (isStaff()) {
        root.append(head(`Sveiki, ${user.name}!`, 'Darbo sritis / Suvestinė', button('Atnaujinti', render, 'quiet')));
        if (user.role === 'Manager') {
            const rows = await api('/orders');
            root.append(
                add(
                    el('div', 'cards summary-grid'),
                    metric('Visi užsakymai', rows.length),
                    metric('Aktyvūs', rows.filter(o => ['Pending', 'Confirmed', 'InProgress'].includes(o.Būsena)).length),
                    metric('Įvykdyti', rows.filter(o => o.Būsena === 'Completed').length)
                ),
                panel('Naujausi užsakymai', table(rows.slice(0, 8), null, false), button('Visi užsakymai', () => go('orders'), 'quiet'))
            );
        }
        else {
            const [users, props, complaints] = await Promise.all([api('/users'), api('/proposals'), api('/complaints')]);
            root.append(
                add(
                    el('div', 'cards summary-grid'),
                    metric('Naudotojai', users.length),
                    metric('Laukiantys pasiūlymai', props.filter(p => p.Būsena === 'Pending').length),
                    metric('Skundai', complaints.length)
                ),
                panel(
                    'Laukiantys pasiūlymai',
                    table(props.filter(p => p.Būsena === 'Pending').slice(0, 8), null, false),
                    button('Atidaryti pasiūlymus', () => go('proposals'), 'quiet')
                )
            );
        }
        root.append(panel('Teikiamos paslaugos', table(s, user.role === 'Manager' ? serviceActions : null)));
        return root;
    }
    const copy = add(
        el('div', 'hero-copy'),
        el('div', 'eyebrow', 'APLINKA. ŽMONĖS. KASDIENYBĖ.'),
        el('h1', '', user ? `Sveiki, ${user.name}!` : 'Švaresnė aplinka prasideda čia.'),
        el(
            'p',
            '',
            user ? 'Jūsų paslaugos, užsakymai ir klientų aptarnavimas – vienoje vietoje.' : 'Pasirūpinkite savo namais ir aplinka paprastai. Raskite reikiamą paslaugą, sužinokite kainą ir užsakykite internetu.'
        ),
        actionRow(
            button('Peržiūrėti paslaugas', () => go('services')),
            button(user ? 'Mano užsakymai' : 'Kaip susisiekti', () => go(user ? 'orders' : 'contacts'), 'hero-secondary')
        )
    );
    const art = el('img', 'hero-image');
    art.src = 'images/hero.png';
    art.alt = '';
    art.width = 900;
    art.height = 650;
    root.append(add(el('section', 'hero'), copy, art));
    if (user?.role === 'Customer') {
        const rows = await api('/orders');
        root.append(
            add(
                el('div', 'cards summary-grid'),
                metric('Visi užsakymai', rows.length),
                metric('Aktyvūs', rows.filter(o => ['Pending', 'Confirmed', 'InProgress'].includes(o.Būsena)).length),
                metric('Įvykdyti', rows.filter(o => o.Būsena === 'Completed').length)
            ),
            add(
                el('div', 'quick-grid'),
                quickLink('orders', 'Sekite užsakymų eigą'),
                quickLink('messages', 'Susisiekite su vadybininku'),
                quickLink('profile', 'Tvarkykite savo paskyrą')
            )
        );
    }
    else
        root.append(add(
            el('div', 'quick-grid'),
            quickLink('prices', 'Aiškios vieneto kainos'),
            quickLink('services', 'Raskite tinkamą paslaugą'),
            quickLink('contacts', 'Pagalba ir informacija')
        ));
    root.append(
        add(
            el('div', 'section-heading'),
            add(el('div'), el('div', 'section-kicker', 'PASIRINKITE PAGAL POREIKĮ'), el('h2', '', 'Teikiamos paslaugos')),
            button('Visos paslaugos', () => go('services'), 'quiet')
        ),
        serviceCards(s)
    );
    root.append(add(
        el('section', 'contact-band'),
        add(
            el('div'),
            el('h2', '', 'Reikia individualaus sprendimo?'),
            el('p', '', 'Aprašykite savo poreikį mūsų klientų aptarnavimo komandai.')
        ),
        button('Susisiekite', () => go('contacts'))
    ));
    return root;
}
// Paslaugų katalogas ir kainoraštis.
async function services(priceOnly = false) {
    const s = await api('/services');
    return add(
        el('div'),
        head(priceOnly ? 'Kainoraštis' : 'Paslaugos', 'Paslaugų aprašymai, vieneto kainos ir sąlygos.'),
        priceOnly || isStaff() ? table(s, user?.role === 'Manager' ? serviceActions : null) : serviceCards(s),
        panel(
            'Kitos paslaugos',
            el('p', '', 'Turite nestandartinių poreikių? Parašykite vadybininkui.'),
            button(
                'Rašyti laišką',
                () => !user ? login() : user.role === 'Customer' || user.role === 'Manager' ? go('messages') : go('contacts'),
                'quiet'
            )
        )
    );
}
// Užsakymų sąrašas, filtrai, istorija ir būsenų keitimas.
async function orders() {
    const rows = await api('/orders');
    const isManager = user.role === 'Manager';
    const root = add(
        el('div'),
        head(isManager ? 'Klientų užsakymai' : 'Mano užsakymai', 'Peržiūrėkite būseną, istoriją ir užsakymo informaciją.')
    );
    const select = el('select');
    select.setAttribute('aria-label', 'Užsakymų filtras');
    for (const [v, t] of [
        ['all', 'Visi užsakymai'],
        ['active', 'Aktyvūs užsakymai'],
        ['Completed', 'Įvykdyti užsakymai'],
        ['Cancelled', 'Atšaukti užsakymai'],
        ['Rejected', 'Atmesti užsakymai']
    ]) {
        const opt = el('option', '', t);
        opt.value = v;
        select.append(opt);
    }
    const target = el('div');
    root.append(add(el('div', 'toolbar'), select), target);
    function draw() {
        const data = rows.filter(r => select.value === 'all' || (select.value === 'active' ? ['Pending', 'Confirmed', 'InProgress'].includes(r.Būsena) : r.Būsena === select.value));
        target.replaceChildren(table(
            data,
            r => {
                const a = [button(
                    'Istorija',
                    async () => {
                        const v = modalVersion, p = pageVersion;
                        const rows = await api(`/orders/${r.Id}/history`);
                        if (v === modalVersion && p === pageVersion && !modal.open)
                            viewDialog('Užsakymo #' + r.Id + ' istorija', table(rows, null, false));
                    },
                    'quiet'
                )];
                const allowed = {
                    Pending: ['Confirmed', 'Rejected', 'Cancelled'],
                    Confirmed: ['InProgress', 'Cancelled'],
                    InProgress: ['Completed', 'Cancelled']
                }[r.Būsena] || [];
                if (isManager && allowed.length)
                    a.push(button(
                        'Keisti būseną',
                        () => form(
                            'Užsakymo būsena',
                            [
                                choice('status', 'Nauja būsena', allowed.map(x => [x, statuses[x]])),
                                area(
                                    'comment',
                                    'Komentaras',
                                    {
                                        required: false
                                    }
                                )
                            ],
                            'Išsaugoti',
                            async (v) => {
                                await api(`/orders/${r.Id}/status`, v);
                                notify('Būsena atnaujinta.');
                                render();
                            }
                        )
                    ));
                else if (!isManager && ['Pending', 'Confirmed'].includes(r.Būsena))
                    a.push(button(
                        'Nutraukti',
                        () => form(
                            'Nutraukti užsakymą',
                            [area(
                                'comment',
                                'Priežastis',
                                {
                                    required: false
                                }
                            )],
                            'Patvirtinti',
                            async (v) => {
                                await api(
                                    `/orders/${r.Id}/status`,
                                    {
                                        status: 'Cancelled',
                                        ...v
                                    }
                                );
                                notify('Užsakymas nutrauktas.');
                                render();
                            }
                        ),
                        'danger'
                    ));
                return a;
            }
        ));
    }
    select.addEventListener('change', draw);
    draw();
    return root;
}
// Naudotojų sąrašas ir administratoriaus rolių valdymas.
async function users() {
    const rows = await api('/users');
    return add(
        el('div'),
        head(user.role === 'Admin' ? 'Naudotojai' : 'Klientai', 'Ieškokite ir rūšiuokite pagal ID, vardą, el. paštą arba rolę.'),
        table(
            rows,
            user.role === 'Admin' ? r => r.Id === user.id ? [] : [button(
                'Keisti rolę',
                () => form(
                    'Keisti rolę: ' + r.Vardas,
                    [choice(
                        'role',
                        'Rolė',
                        [['Customer', 'Klientas'], ['Manager', 'Vadybininkas'], ['Admin', 'Administratorius']],
                        {
                            value: r.Rolė
                        }
                    )],
                    'Išsaugoti',
                    async (v) => {
                        await api(`/users/${r.Id}/role`, v);
                        notify('Rolė pakeista.');
                        render();
                    }
                ),
                'quiet'
            )] : null
        )
    );
}
// Naujos paslaugos pasiūlymo forma.
function propose() {
    form(
        'Naujos paslaugos pasiūlymas',
        [
            field('name', 'Pavadinimas'),
            area('description', 'Aprašymas'),
            field('unit', 'Matavimo vienetas'),
            num(
                'price',
                'Kaina (€)',
                {
                    min: 0,
                    step: 0.01
                }
            ),
            area('conditions', 'Sąlygos')
        ],
        'Siųsti administratoriui',
        async (v) => {
            await api('/proposals', v);
            notify('Pasiūlymas pateiktas.');
            render();
        }
    );
}
// Pasiūlymų sąrašas ir administratoriaus sprendimas.
async function proposals() {
    const rows = await api('/proposals');
    return add(
        el('div'),
        head(
            'Paslaugų pasiūlymai',
            'Naujos paslaugos įtraukiamos po administratoriaus patvirtinimo.',
            user.role === 'Manager' ? button('Naujas pasiūlymas', propose) : null
        ),
        table(
            rows,
            user.role === 'Admin' ? r => r.Būsena === 'Pending' ? [button(
                'Sprendimas',
                () => form(
                    'Pasiūlymo sprendimas',
                    [choice('accept', 'Sprendimas', [['yes', 'Priimti'], ['no', 'Atmesti']]), area('comment', 'Komentaras vadybininkui')],
                    'Patvirtinti',
                    async (v) => {
                        await api(
                            `/proposals/${r.Id}/decision`,
                            {
                                accept: v.accept === 'yes',
                                comment: v.comment
                            }
                        );
                        notify('Sprendimas išsaugotas.');
                        render();
                    }
                )
            )] : [] : null
        )
    );
}
// Pokalbis: EventSource gauna žinutes, POST užklausa jas išsiunčia.
async function messages() {
    const version = pageVersion, currentUser = user, root = add(el('div'), head('Klientų aptarnavimas', 'Žinutės atnaujinamos automatiškai per serverio įvykius.'));
    let id = currentUser.id, selection = 0;
    const target = el('div');
    function connect() {
        const generation = ++selection;
        if (stream) {
            stream.close();
            stream = null;
        }
        target.replaceChildren();
        if (!id) {
            target.append(el('div', 'empty', 'Pasirinkite klientą.'));
            return;
        }
        const currentId = id, state = el('p', 'muted', 'Jungiamasi...'), list = el('div', 'chat-list'), f = el('form', 'chat-compose'), input = el('textarea');
        input.required = true;
        input.maxLength = 4000;
        input.placeholder = 'Parašykite žinutę...';
        input.setAttribute('aria-label', 'Žinutė');
        const send = el('button', '', 'Siųsti');
        send.type = 'submit';
        f.append(input, send);
        target.append(panel('Pokalbis', state, list, f));
        const conn = new EventSource('/api/messages/' + currentId + '/stream');
        stream = conn;
        conn.onopen = () => {
            state.textContent = 'Prisijungta · žinutės gyvai';
        };
        conn.onmessage = e => {
            if (version !== pageVersion || generation !== selection)
                return;
            try {
                const rows = JSON.parse(e.data);
                const nearBottom = list.scrollHeight - list.scrollTop - list.clientHeight < 80;
                list.replaceChildren();
                for (const r of rows)
                    list.append(add(el('article', 'message'), el('strong', '', r.Siuntėjas), el('p', '', r.Žinutė), el('small', '', r.Data)));
                if (!rows.length)
                    list.append(el('p', 'muted', 'Žinučių nėra.'));
                if (nearBottom)
                    list.scrollTop = list.scrollHeight;
                state.textContent = 'Prisijungta · žinutės gyvai';
            }
            catch {
                state.textContent = 'Nepavyko nuskaityti žinučių.';
            }
        };
        conn.onerror = async () => {
            if (version !== pageVersion || generation !== selection)
                return;
            state.textContent = 'Ryšys nutrūko. Jungiamasi iš naujo...';
            try {
                const me = await api('/me');
                if (!me.user || me.user.role !== currentUser.role) {
                    conn.close();
                    if (version === pageVersion)
                        go('home');
                }
            }
            catch {
            }
        };
        f.addEventListener(
            'submit',
            async (e) => {
                e.preventDefault();
                if (send.disabled)
                    return;
                send.disabled = true;
                try {
                    await api(
                        '/messages/' + currentId,
                        {
                            body: input.value
                        }
                    );
                    input.value = '';
                }
                catch (e) {
                    notify(e.message, true);
                }
                finally {
                    send.disabled = false;
                }
            }
        );
    }
    if (currentUser.role === 'Manager') {
        const clients = await api('/users');
        const select = el('select');
        select.setAttribute('aria-label', 'Klientas');
        const placeholder = el('option', '', 'Pasirinkite klientą');
        placeholder.value = '';
        select.append(placeholder);
        for (const r of clients) {
            const o = el('option', '', `#${r.Id} ${r.Vardas} (${r.Email})`);
            o.value = r.Id;
            select.append(o);
        }
        id = 0;
        select.addEventListener(
            'change',
            () => {
                id = Number(select.value);
                connect();
            }
        );
        root.append(add(el('div', 'toolbar'), select));
    }
    root.append(target);
    if (version === pageVersion)
        connect();
    return root;
}
// Viešų atsiliepimų kortelės.
function reviewCards(rows) {
    if (!rows.length)
        return el('div', 'empty', 'Atsiliepimų dar nėra.');
    const cards = el('div', 'cards review-grid');
    for (const r of rows) {
        const rating = Math.max(0, Math.min(5, Math.round(Number(r.Įvertinimas) || 0)));
        const stars = el('div', 'stars', '★'.repeat(rating) + '☆'.repeat(5 - rating));
        stars.setAttribute('aria-label', `${rating} iš 5`);
        cards.append(add(
            el('article', 'panel review-card'),
            stars,
            el('p', 'review-text', r.Atsiliepimas),
            el('strong', '', r.Klientas),
            el('small', 'muted', r.Data)
        ));
    }
    return cards;
}
// Atsiliepimų puslapis ir kliento atsiliepimo forma.
async function reviews() {
    const rows = await api('/reviews');
    return add(
        el('div'),
        head(
            'Atsiliepimai',
            'Klientų patirtis ir paslaugų įvertinimai.',
            user?.role === 'Customer' ? button(
                'Rašyti atsiliepimą',
                () => form(
                    'Atsiliepimas',
                    [
                        num(
                            'rating',
                            'Įvertinimas (1–5)',
                            {
                                min: 1,
                                max: 5,
                                step: 1,
                                value: 5
                            }
                        ),
                        area('body', 'Atsiliepimas')
                    ],
                    'Paskelbti',
                    async (v) => {
                        await api('/reviews', v);
                        notify('Atsiliepimas paskelbtas.');
                        render();
                    }
                )
            ) : null
        ),
        isStaff() ? table(rows) : reviewCards(rows),
        user?.role === 'Customer' ? panel('Skundas administratoriui', el('p', 'muted', 'Skundai nėra vieši.'), button('Rašyti skundą', complaint, 'quiet')) : null
    );
}
// Privatus skundas administratoriui.
function complaint() {
    form(
        'Privatus skundas administratoriui',
        [area('body', 'Skundo tekstas')],
        'Siųsti',
        async (v) => {
            await api('/complaints', v);
            notify('Skundas perduotas administratoriui.');
        }
    );
}
// Skelbimų sąrašas ir vadybininko skelbimo forma.
async function announcements() {
    const rows = await api('/announcements');
    const root = add(
        el('div'),
        head(
            'Vieši skelbimai',
            'Naujausia informacija klientams.',
            user?.role === 'Manager' ? button(
                'Naujas skelbimas',
                () => form(
                    'Naujas skelbimas',
                    [field('title', 'Pavadinimas'), area('body', 'Tekstas')],
                    'Paskelbti',
                    async (v) => {
                        await api('/announcements', v);
                        notify('Skelbimas paskelbtas.');
                        render();
                    }
                )
            ) : null
        )
    );
    if (isStaff()) {
        root.append(table(rows));
        return root;
    }
    if (!rows.length)
        root.append(el('div', 'empty', 'Skelbimų dar nėra.'));
    for (const r of rows)
        root.append(panel(r.Pavadinimas, el('p', '', r.Tekstas), el('small', 'muted', r.Data)));
    return root;
}
// Finansinės ataskaitos, mokesčio tarifas, išlaidos ir veiksmai pagal rolę.
async function finance() {
    const [reports, expenses, tax] = await Promise.all([api('/reports'), api('/expenses'), api('/tax')]);
    const latest = reports[0];
    return add(
        el('div'),
        head(
            'Finansinės ataskaitos',
            'Mėnesio pajamos, išlaidos, mokestis ir pelnas.',
            user.role === 'Manager' ? button(
                'Generuoti ataskaitą',
                () => form(
                    'Mėnesinė ataskaita',
                    [
                        field(
                            'month',
                            'Mėnuo',
                            'month',
                            {
                                value: previousMonth(),
                                max: previousMonth()
                            }
                        ),
                        choice('send', 'El. paštas', [['no', 'Tik išsaugoti'], ['yes', 'Siųsti administratoriui']])
                    ],
                    'Generuoti',
                    async (v) => {
                        const r = await api(
                            '/reports',
                            {
                                month: v.month + '-01',
                                send: v.send === 'yes'
                            }
                        );
                        notify(r.message);
                        render();
                    }
                )
            ) : null
        ),
        latest ? add(
            el('div', 'cards'),
            metric('Pajamos · ' + latest.Mėnuo, money(latest.Pajamos)),
            metric('Išlaidos', money(latest.Išlaidos)),
            metric('Mokestis', money(latest.Mokestis)),
            metric('Pelnas', money(latest.Pelnas))
        ) : null,
        panel(
            'Mokesčio tarifas',
            el('p', 'muted', `Dabartinis mokomasis tarifas: ${tax.rate} %. Tai nėra oficiali mokesčių apskaita.`),
            user.role === 'Manager' ? button(
                'Keisti tarifą',
                () => form(
                    'Mokesčio tarifas',
                    [num(
                        'rate',
                        'Tarifas %',
                        {
                            min: 0,
                            max: 100,
                            step: 0.01,
                            value: tax.rate
                        }
                    )],
                    'Išsaugoti',
                    async (v) => {
                        await api('/tax', v);
                        notify('Tarifas atnaujintas.');
                        render();
                    }
                ),
                'quiet'
            ) : null
        ),
        panel(
            'Mėnesinės ataskaitos',
            table(
                reports,
                r => [
                    button('Atsisiųsti TXT', () => downloadReport(r), 'quiet'),
                    ...(user.role === 'Admin' && r.Siuntimas === 'NeedsReview' ? [button(
                        'Leisti siųsti dar kartą',
                        () => form(
                            'Patikrinkite el. pašto gavimą',
                            [choice('confirm', 'Ar įsitikinote, kad laiškas negautas?', [['yes', 'Taip, leidžiu pakartoti']])],
                            'Leisti',
                            async () => {
                                await api('/reports/' + r.Mėnuo + '/retry', {});
                                notify('Siuntimas vėl leidžiamas.');
                                render();
                            }
                        ),
                        'danger'
                    )] : [])
                ]
            )
        ),
        panel(
            'Išlaidos',
            user.role === 'Manager' ? add(
                el('div', 'toolbar'),
                button(
                    'Pridėti išlaidą',
                    () => form(
                        'Nauja išlaida',
                        [
                            field('description', 'Aprašymas'),
                            num(
                                'value',
                                'Suma (€)',
                                {
                                    min: 0,
                                    step: 0.01
                                }
                            ),
                            field(
                                'date',
                                'Data',
                                'date',
                                {
                                    value: dateLocal(),
                                    max: dateLocal()
                                }
                            )
                        ],
                        'Išsaugoti',
                        async (v) => {
                            await api('/expenses', v);
                            notify('Išlaida įrašyta.');
                            render();
                        }
                    )
                )
            ) : null,
            table(expenses)
        )
    );
}
// Sukuria TXT failą naršyklėje.
function downloadReport(r) {
    const content = 'Komunalinės paslaugos – ' + r.Mėnuo + '\n' + ['Pajamos', 'Išlaidos', 'Mokestis', 'Pelnas'].map(k => k + ': ' + money(r[k])).join('\n');
    const url = URL.createObjectURL(new Blob(
        [content],
        {
            type: 'text/plain;charset=utf-8'
        }
    ));
    const a = el('a');
    a.href = url;
    a.download = 'Ataskaita-' + r.Mėnuo + '.txt';
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
// Paskyros informacija ir slaptažodžio keitimas.
function profile() {
    return add(
        el('div'),
        head('Mano paskyra', 'Asmeninė informacija ir saugumas.'),
        panel(
            'Paskyros informacija',
            el('p', '', 'Vardas: ' + user.name),
            el('p', '', 'El. paštas: ' + user.email),
            el('p', '', '' + roleNames[user.role]),
            button(
                'Keisti slaptažodį',
                () => form(
                    'Slaptažodžio keitimas',
                    [
                        field(
                            'oldPassword',
                            'Dabartinis slaptažodis',
                            'password',
                            {
                                autocomplete: 'current-password'
                            }
                        ),
                        field(
                            'newPassword',
                            'Naujas slaptažodis',
                            'password',
                            {
                                autocomplete: 'new-password',
                                minLength: 8
                            }
                        )
                    ],
                    'Išsaugoti',
                    async (v) => {
                        await api('/password', v);
                        notify('Slaptažodis pakeistas. Prisijunkite iš naujo.');
                        user = null;
                        go('home');
                    }
                )
            )
        )
    );
}
// Kontaktų puslapis.
function contacts() {
    return add(
        el('div'),
        head('Kontaktai', 'Susisiekite su klientų aptarnavimo komanda.'),
        panel(
            'Kontaktinė informacija',
            el('p', '', 'El. paštas: info@example.com'),
            el('p', '', 'Darbo laikas: I–V 8:00–17:00'),
            el('p', 'muted', 'Kontaktai demonstraciniai.'),
            button(
                'Rašyti vadybininkui',
                () => user?.role === 'Customer' || user?.role === 'Manager' ? go('messages') : user ? notify('Ši funkcija skirta klientams ir vadybininkams.') : login()
            )
        )
    );
}
// Informacija apie mokomąjį projektą.
function about() {
    return add(
        el('div'),
        head('Apie įmonę', 'Komunalinės paslaugos – aplinkos priežiūros savitarna.'),
        panel(
            'Mūsų veikla',
            el(
                'p',
                '',
                'Teikiame atliekų tvarkymo, aplinkos priežiūros, mechanizmų ir biotualetų nuomos, laiptinių, gatvių apšvietimo ir kapaviečių priežiūros paslaugas.'
            ),
            el('p', 'muted', '')
        )
    );
}
const renderers = {
    home,
    services: () => services(false),
    prices: () => services(true),
    orders,
    users,
    proposals,
    messages,
    reviews,
    announcements,
    finance,
    profile,
    contacts,
    about,
    complaints: async () => add(
        el('div'),
        head('Privatūs skundai', 'Tik administratoriui.'),
        table(
            await api('/complaints'),
            r => r.Būsena === 'Open' ? [button(
                'Išnagrinėti',
                () => form(
                    'Skundo sprendimas',
                    [area('resolution', 'Sprendimas')],
                    'Išsaugoti',
                    async (v) => {
                        await api('/complaints/' + r.Id + '/resolve', v);
                        notify('Skundas išnagrinėtas.');
                        render();
                    }
                )
            )] : []
        )
    ),
    audit: async () => add(el('div'), head('Veiksmų istorija', 'Pagrindiniai administravimo veiksmai.'), table(await api('/audit')))
};
// Pagrindinė navigacijos funkcija: gauna sesiją, parenka puslapį, atvaizduoja turinį.
async function render() {
    if (stream) {
        stream.close();
        stream = null;
    }
    const version = ++pageVersion;
    try {
        const me = await api('/me');
        if (version !== pageVersion)
            return;
        user = me.user;
        let page = location.hash.slice(1) || 'home';
        if (!pages().includes(page))
            page = 'home';
        navigation(page);
        main.replaceChildren(el('p', 'muted', 'Kraunama...'));
        const result = await renderers[page]();
        if (version === pageVersion)
            main.replaceChildren(result);
    }
    catch (e) {
        if (version === pageVersion)
            main.replaceChildren(el('p', 'error', e.message), button('Bandyti dar kartą', render, 'quiet'));
    }
}
$('.skip-link').addEventListener(
    'click',
    e => {
        e.preventDefault();
        main.focus();
    }
);
window.addEventListener('hashchange', render);
window.addEventListener('pagehide', () => stream?.close());
window.addEventListener(
    'pageshow',
    e => {
        if (e.persisted)
            render();
    }
);
render();
