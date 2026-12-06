# Naršyklės testas su imituotu API ir SSE. Tikras C# serveris čia nepaleidžiamas.
# Priklausomybė: pip install playwright; playwright install chromium
import os
from pathlib import Path
from playwright.sync_api import sync_playwright
root = Path(__file__).resolve().parents[1] / 'Komunalines.Web' / 'wwwroot'
users = [{'id': 1, 'name': 'Administratorius', 'email': 'admin@demo.lt', 'role': 'Admin'}, {'id': 2, 'name': 'Vadybininkas', 'email': 'manager@demo.lt', 'role': 'Manager'}, {'id': 3, 'name': 'Klientas', 'email': 'klientas@demo.lt', 'role': 'Customer'}]
service = {'Id': 1, 'Paslauga': 'Atliekų išvežimas', 'Aprašymas': 'Aprašymas', 'Vienetas': 'vnt.', 'Kaina': 35, 'Sąlygos': 'Sąlygos', 'Aktyvi': 1}
state = {'user': None, 'orders': [], 'messages': [], 'requests': []}
with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_PATH'), headless=True, args=['--no-sandbox', '--disable-dev-shm-usage'])
    page = browser.new_page(viewport={'width': 1280, 'height': 800})
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.expose_function('mockApi', lambda path, method, body: mockapi(path, method, body))

    def mockapi(path, method, v):
        p = path[4:]
        u = state['user']
        status = 200
        data = None
        if method == 'GET':
            data = {'/me': {'user': u}, '/services': [service], '/orders': state['orders'], '/users': [{'Id': x['id'], 'Vardas': x['name'], 'Email': x['email'], 'Rolė': x['role']} for x in users], '/reviews': [], '/announcements': [], '/proposals': [], '/complaints': [{'Id': 1, 'Klientas': 'Klientas', 'Skundas': 'Test', 'Būsena': 'Open', 'Sprendimas': ''}], '/audit': [], '/reports': [], '/expenses': [], '/tax': {'rate': 15}}.get(p, [])
        else:
            state['requests'].append((p, v))
            if p == '/login':
                state['user'] = next((x for x in users if x['email'] == v['email']), None)
                data = state['user']
                status = 200 if data else 401
            if p == '/logout':
                state['user'] = None
            if p == '/orders':
                if v['expectedUnitPrice'] != service['Kaina']:
                    status = 400
                    data = {'error': 'Kaina pasikeitė'}
                else:
                    state['orders'].append({'Id': 1, 'Klientas': 'Klientas', 'Paslauga': service['Paslauga'], 'Kiekis': v['quantity'], 'Suma': v['quantity'] * service['Kaina'], 'Būsena': 'Pending'})
            if p.startswith('/messages/'):
                state['messages'].append({'Id': len(state['messages']) + 1, 'Siuntėjas': 'Klientas', 'Žinutė': v['body'], 'Data': '2026-12-05'})
        return {'status': status, 'data': data}
    page.evaluate("window.fetch=async (path,options={})=>{const r=await mockApi(path,options.method||'GET',options.body?JSON.parse(options.body):null);return {ok:r.status<400,status:r.status,text:async()=>JSON.stringify(r.data)};};window.EventSource=class {constructor(url){this.url=url;window.mockStream=this;setTimeout(()=>{if(!this.closed)this.onopen?.({});},0);}close(){this.closed=true;}};window.emitMessages=(rows)=>window.mockStream?.onmessage?.({data:JSON.stringify(rows)});")
    html = (root / 'index.html').read_text().replace('<link rel="stylesheet" href="styles.css"><script defer src="app.js"></script>', '')
    page.set_content(html)
    page.add_style_tag(path=str(root / 'styles.css'))
    page.add_script_tag(path=str(root / 'app.js'))
    page.get_by_role('button', name='Užsakyti', exact=True).click()
    page.locator('input[name=email]').fill(users[2]['email'])
    page.locator('input[name=password]').fill('Klientas123!')
    page.get_by_role('dialog').get_by_role('button', name='Prisijungti').click()
    page.get_by_role('dialog').get_by_text('Užsakymas: Atliekų išvežimas').wait_for()
    print('PASS guest order resumes after login')
    page.locator('input[name=quantity]').fill('3')
    assert '105' in page.locator('output').inner_text()
    page.locator('input[name=address]').fill('Vilnius')
    service['Kaina'] = 40
    page.get_by_role('button', name='Patvirtinti kainą ir užsakyti').click()
    page.get_by_text('Bendra suma:', exact=False).filter(has_text='120').wait_for()
    assert not state['orders']
    assert page.locator('input[name=address]').input_value() == 'Vilnius'
    page.get_by_role('button', name='Patvirtinti kainą ir užsakyti').click()
    page.get_by_role('heading', name='Mano užsakymai').wait_for()
    assert state['requests'][-1][1]['expectedUnitPrice'] == 40
    print('PASS live quote + changed price reconfirmation + draft preserved')
    assert page.get_by_role('option', name='Atmesti užsakymai').count() == 1
    print('PASS rejected filter')
    page.get_by_role('link', name='Žinutės').click()
    page.get_by_text('Prisijungta · žinutės gyvai').wait_for()
    page.get_by_role('textbox', name='Žinutė').fill('Testas')
    page.get_by_role('button', name='Siųsti', exact=True).click()
    page.wait_for_timeout(200)
    page.evaluate('(rows)=>emitMessages(rows)', state['messages'])
    page.get_by_text('Testas', exact=True).wait_for()
    state['messages'].append({'Id': 2, 'Siuntėjas': 'Vadybininkas', 'Žinutė': 'Atsakymas gyvai', 'Data': '2026-12-05'})
    page.evaluate('(rows)=>emitMessages(rows)', state['messages'])
    page.get_by_text('Atsakymas gyvai').wait_for()
    print('PASS SSE messages without page refresh (mock EventSource)')
    page.get_by_role('button', name='Atsijungti').click()
    page.get_by_role('button', name='Prisijungti').wait_for()
    page.get_by_role('button', name='Prisijungti').click()
    page.locator('input[name=email]').fill(users[0]['email'])
    page.locator('input[name=password]').fill('Admin123!')
    page.get_by_role('dialog').get_by_role('button', name='Prisijungti').click()
    page.get_by_role('link', name='Naudotojai').click()
    # Palaukiame, kol pasikeis puslapis, kad nebūtų tikrinama ankstesnė lentelė.
    page.get_by_role('heading', name='Naudotojai', exact=True).wait_for()
    page.get_by_role('searchbox').fill('Vadybininkas')
    assert page.locator('tbody tr').count() == 1
    assert 'Vadybininkas' in page.locator('tbody').inner_text()
    print('PASS Lithuanian role search')
    page.get_by_role('link', name='Skundai').click()
    page.get_by_role('button', name='Išnagrinėti').click()
    page.locator('textarea[name=resolution]').fill('Išnagrinėta')
    page.get_by_role('button', name='Išsaugoti').click()
    page.get_by_role('dialog').wait_for(state='hidden')
    print('PASS complaint resolution UI')
    for w in [320, 375, 768, 1280]:
        page.set_viewport_size({'width': w, 'height': 800})
        page.get_by_role('link', name='Naudotojai').click()
        page.get_by_role('heading', name='Naudotojai').wait_for()
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+1'), (w, page.evaluate('document.documentElement.scrollWidth'))
        page.get_by_role('link', name='Pradžia').click()
        page.get_by_role('heading', name='Sveiki, Administratorius!').wait_for()
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+1'), w
    print('PASS responsive 320/375/768/1280px')
    assert not errors, errors
    print('PASS no page JS exceptions')
    if os.environ.get('KOM_SCREENSHOTS') == '1':
        page.screenshot(path=str(root.parents[1] / 'Perziura' / 'Administratorius_V2.png'), full_page=True)
        page.set_viewport_size({'width': 375, 'height': 812})
        page.screenshot(path=str(root.parents[1] / 'Perziura' / 'Telefonas_V2.png'), full_page=True)
    browser.close()
