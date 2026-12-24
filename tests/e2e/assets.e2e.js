// v1.8: asset management — ITC adds unassigned stock and it is in the in-stock report at once; request from stock with
// recommendation, reservation, IT approval, issue and acknowledgement; purchase with budget, sanction, order, part receipt;
// return, repair, transfer between offices, disposal, import with preview, holder matching, verification, access; 404s; exports.
// Demo accounts: itc = ITC group, publisher = custodian, ithead = IT Approver, cs = Finance, coo = Viewer, approver1/2, staff.
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const fs = require('fs');
const B = process.env.BASE_URL || 'http://127.0.0.1:8080', OUT = process.argv[2], NOPDF = process.env.SKIP_PDF === '1';
(async () => {
  const b = await chromium.launch(); let f = 0; const ck = (c, m) => { console.log((c ? 'PASS ' : 'FAIL ') + m); if (!c) f++; };
  const errs = [];
  const as = async (user, vw) => {
    const ctx = await b.newContext({ viewport: vw || { width: 1366, height: 900 }, acceptDownloads: true }); const p = await ctx.newPage();
    p.on('console', m => { if (m.type() === 'error' && !/404/.test(m.text())) errs.push(user + ': ' + m.text()); });
    p.on('dialog', d => d.accept());
    await p.goto(B + '/Account/Login'); await p.fill('#Username', user); await p.fill('#Password', 'Nabcons@2026');
    await p.click('button[type=submit]'); await p.waitForLoadState('networkidle'); return p;
  };
  const submit = async (p, sel) => { await Promise.all([p.waitForNavigation(), p.click(sel)]); };
  const status = async (p, url) => (await p.goto(B + url)).status();
  const text = async p => p.locator('#main').innerText();
  const download = async (p, url) => {
    const [d] = await Promise.all([p.waitForEvent('download'), p.evaluate(u => { const a = document.createElement('a'); a.href = u; document.body.appendChild(a); a.click(); }, url)]);
    const path = OUT + '/' + d.suggestedFilename(); await d.saveAs(path); return fs.readFileSync(path);
  };
  const plus = d => new Date(Date.now() + 330 * 60000 + d * 86400000).toISOString().slice(0, 10);
  const act = async (p, url, action, fill) => { await p.goto(B + url); if (fill) await fill(p); await submit(p, `button[name=act][value=${action}]`); };
  const shot = (p, n) => p.screenshot({ path: OUT + '/' + n + '.png', fullPage: true });

  // ---- ITC member: add one asset without a holder
  const itc = await as('itc');
  await itc.goto(B + '/Assets/Add');
  ck(await itc.locator('label:has-text("Holder"), label:has-text("Employee")').count() === 0, 'the add form has no holder field');
  await itc.selectOption('#type', { label: 'Laptop' }); await itc.fill('#make', 'Dell'); await itc.fill('#model', 'Latitude E2E');
  await itc.selectOption('#office', { label: 'Mumbai (Head Office)' }); await itc.selectOption('#cond', 'Working'); await itc.fill('#place', 'IT store, shelf 1'); await itc.fill('#serial', 'E2E-SER-1');
  await shot(itc, 'a1-add');
  await submit(itc, 'button[name=save][value=true]');
  ck((await text(itc)).includes('not assigned to anyone'), 'asset added without assigning');
  const row = itc.locator('#stock tr', { hasText: 'E2E-SER-1' });
  ck(await row.count() === 1 && /Not assigned/.test(await row.innerText()) && /Yes/.test(await row.innerText()), 'it is in the in-stock report at once, unassigned and free to issue');
  ck((await row.innerText()).includes('Naveen Kumar'), 'the report shows who added it');
  await shot(itc, 'a2-stock');
  // not working: in stock, not free
  await itc.goto(B + '/Assets/Add');
  await itc.selectOption('#type', { label: 'Desktop' }); await itc.fill('#make', 'HP'); await itc.fill('#model', 'Tower E2E'); await itc.selectOption('#office', { label: 'Mumbai (Head Office)' });
  await itc.selectOption('#cond', 'NotWorking'); await itc.fill('#place', 'IT store'); await itc.fill('#serial', 'E2E-SER-2'); await submit(itc, 'button[name=save][value=true]');
  ck(/No\s+Condition: not working/.test(await itc.locator('#stock tr', { hasText: 'E2E-SER-2' }).innerText()), 'a non-working asset is in stock but not free to issue');
  // batch with a duplicate stops everything; corrected batch saves all
  const batch = async units => {
    await itc.goto(B + '/Assets/Add'); await itc.selectOption('#type', { label: 'Laptop' }); await itc.fill('#make', 'Lenovo'); await itc.fill('#model', 'Batch E2E'); await itc.selectOption('#office', { label: 'New Delhi' });
    await itc.selectOption('#cond', 'Working'); await itc.fill('#place', 'Store'); await itc.click('summary:has-text("Add several")'); await itc.fill('#units', units); await submit(itc, 'button[name=save][value=true]');
  };
  const ten = Array.from({ length: 10 }, (_, i) => `BATCH-${100 + i}`);
  await batch(ten.slice(0, 9).concat('e2e ser 1').join('\n'));
  ck((await text(itc)).includes('Nothing has been saved') && (await text(itc)).includes('already in the register'), 'one duplicate serial number stops the whole batch');
  await itc.goto(B + '/Assets/Stock?Q=BATCH-'); ck(await itc.locator('#stock tr').count() === 0, 'nothing of the failed batch was saved');
  await batch(ten.join('\n')); await itc.goto(B + '/Assets/Stock?Q=BATCH-');
  ck(await itc.locator('#stock tbody tr, #stock tr:has(td)').count() === 10, 'a batch of 10 is saved together');
  ck((await download(itc, '/Assets/Stock?handler=Export&format=xlsx')).slice(0, 2).toString() === 'PK', 'in-stock report exports to Excel');
  if (!NOPDF) ck((await download(itc, '/Assets/Stock?handler=Export&format=pdf')).slice(0, 4).toString() === '%PDF', 'in-stock report exports to PDF');
  ck(await status(itc, '/Assets/Register') === 404 && await status(itc, '/Assets/Access') === 404, 'ITC member has no register or access page');

  // ---- others cannot add
  const st = await as('staff');
  ck(await status(st, '/Assets/Add') === 404 && await status(st, '/Assets/Stock') === 404 && await status(st, '/Assets/Import') === 404, 'staff outside ITC cannot add assets or open the stock report');
  await st.goto(B + '/Assets/Mine'); ck((await text(st)).includes('SYNL0009'), 'staff see the laptop in their name');

  // ---- request served from stock
  await st.goto(B + '/Assets/New');
  await st.selectOption('#type', { label: 'Laptop' }); await st.selectOption('#office', { label: 'Mumbai (Head Office)' }); await st.selectOption('#rec', { label: 'Rajesh Iyer' }); await st.fill('#pur', 'Field survey work (e2e)');
  await shot(st, 'a3-new'); await submit(st, 'form.card button[type=submit]');
  const req = new URL(st.url()).pathname; const number = (await st.locator('h1').innerText()).trim();
  ck(/^NCS\/AST\/HO\/\d{4}-\d{2}\/\d{5}$/.test(number), 'request number ' + number);
  const a1 = await as('approver1'); await a1.goto(B + '/Desk'); ck((await text(a1)).includes(number), 'the request is on the recommending officer\'s My Desk');
  await act(a1, req, 'Recommend');
  const cu = await as('publisher'); await cu.goto(B + req);
  await shot(cu, 'a4-stockcheck');
  await cu.locator('tr', { hasText: 'E2E-SER-1' }).locator('input[type=checkbox]').check(); await submit(cu, 'button[name=act][value=Reserve]');
  ck((await text(cu)).includes('Issue approval'), 'reserved, now with IT');
  await itc.goto(B + '/Assets/Stock?Q=E2E-SER-1'); ck(await itc.locator('#stock tr').count() === 0, 'a reserved asset has left the in-stock report');
  await itc.goto(B + req); ck(!(await itc.content()).includes('value="ApproveIssue"'), 'the ITC right alone cannot approve');
  const it = await as('ithead'); await act(it, req, 'ApproveIssue');
  await cu.goto(B + req); await cu.locator('.action-panel input[type=checkbox]').first().check(); await submit(cu, 'button:has-text("Issue the ticked")');
  if (!NOPDF) ck((await download(cu, req + '?handler=Handover')).slice(0, 4).toString() === '%PDF', 'handover slip is a PDF');
  await st.goto(B + '/Desk'); ck((await st.content()).includes('To acknowledge'), 'the holder is asked to acknowledge');
  await st.goto(B + '/Assets/Mine'); await submit(st, 'button:has-text("I have received it")');
  await st.goto(B + req); ck((await text(st)).includes('Closed'), 'request closed after the acknowledgement');
  await shot(st, 'a5-closed');

  // ---- purchase: two units, budget, sanction, order above the sanction, part receipt
  await st.goto(B + '/Assets/New'); await st.selectOption('#type', { label: 'Tablet' }); await st.fill('#qty', '2'); await st.selectOption('#office', { label: 'New Delhi' }); await st.selectOption('#rec', { label: 'Rajesh Iyer' }); await st.fill('#pur', 'Data collection (e2e)');
  await submit(st, 'form.card button[type=submit]'); const buy = new URL(st.url()).pathname;
  await act(a1, buy, 'Recommend'); await act(cu, buy, 'NotAvailable');
  await it.goto(B + buy); await it.fill('#est', '80,000'); await it.fill('#pro', '10 inch, 4G'); await submit(it, '.action-panel button.success');
  const fi = await as('cs'); await fi.goto(B + buy); await fi.fill('#bh', 'IT equipment 2026-27'); await submit(fi, '.action-panel button.success');
  const a2 = await as('approver2'); await act(a2, buy, 'Sanction');
  const order = async v => { await it.goto(B + buy); await it.fill('#or', 'GEMC-E2E-1'); await it.fill('#ov', 'Sample Systems'); await it.fill('#od', plus(0)); await it.fill('#oa', v); await submit(it, 'form:has(#or) button'); };
  await order('95,000'); ck((await text(it)).includes('Purchase proposal') && (await text(it)).includes('fresh sanction'), 'an order above the sanction goes back for a fresh sanction');
  await it.fill('#est', '95,000'); await it.fill('#pro', '10 inch, 4G, revised'); await submit(it, '.action-panel button.success');
  await fi.goto(B + buy); await fi.fill('#bh', 'IT equipment 2026-27'); await submit(fi, '.action-panel button.success'); await act(a2, buy, 'Sanction'); await order('95,000');
  ck((await text(it)).includes('Order above the sanctioned amount') && !(await it.content()).includes('OrderAboveSanction'), 'the history is in plain words');
  const receive = async s => { await cu.goto(B + buy); await cu.fill('#mk', 'Samsung'); await cu.fill('#md', 'Tab E2E'); await cu.fill('#sp', 'Store'); await cu.fill('#un', s); await submit(cu, 'form:has(#un) button'); };
  await receive('TAB-E2E-1'); ck((await text(cu)).includes('received 1 of 2'), 'part receipt'); await shot(cu, 'a6-purchase');
  await receive('TAB-E2E-2');
  await cu.goto(B + buy); for (const c of await cu.locator('form:has(input[value=Issue]) input[type=checkbox]').all()) await c.check(); await submit(cu, 'button:has-text("Issue the ticked")');
  await st.goto(B + '/Assets/Mine'); await submit(st, 'button:has-text("I have received it")'); await submit(st, 'button:has-text("I have received it")');
  await st.goto(B + buy); ck((await text(st)).includes('Closed'), 'purchase request closed after both acknowledgements');

  // ---- return to the store, transfer to another office
  await st.goto(B + '/Assets/Mine'); await submit(st, '.card:has-text("E2E-SER-1") button:has-text("Return it")');
  await cu.goto(B + '/Assets/Requests?view=waiting'); await submit(cu, '.card:has-text("Assets to receive") a[href^="/Assets/Item/"]'); const item = new URL(cu.url()).pathname;
  await cu.selectOption('#rc', 'Working'); await submit(cu, 'button:has-text("Received")');
  ck((await text(cu)).includes('free to issue'), 'returned asset is free to issue again');
  await cu.selectOption('#do', { label: 'New Delhi' }); await submit(cu, 'button:has-text("Send")'); ck((await text(cu)).includes('In transit'), 'sent to another office');
  await submit(cu, 'button:has-text("Received in order")'); ck((await text(cu)).includes('New Delhi'), 'received at the other office'); await shot(cu, 'a7-item');

  // ---- repair
  await st.goto(B + '/Assets/Mine'); await submit(st, '.card:has-text("SYNL0009") a:has-text("Report a fault")'); await st.fill('#pur', 'Screen flickers'); await submit(st, 'form.card button[type=submit]'); const rep = new URL(st.url()).pathname;
  await act(it, rep, 'AssessRepair'); await it.selectOption('#rs', 'holder'); await submit(it, 'form:has(#rs) button'); ck((await text(it)).includes('Repaired, back with the holder'), 'repair finished and asset back with the holder');

  // ---- disposal of the non-working desktop
  await cu.goto(B + '/Assets/Disposal'); await Promise.all([cu.waitForNavigation(), cu.selectOption('#o', { label: 'Mumbai (Head Office)' })]);
  await cu.locator('tr', { hasText: 'Tower E2E' }).locator('input').check(); await submit(cu, 'button:has-text("Continue")'); await cu.fill('#pur', 'Beyond repair'); await submit(cu, 'form.card button[type=submit]'); const dis = new URL(cu.url()).pathname;
  await it.goto(B + dis); await it.fill('#pro', 'Motherboard failed'); await submit(it, '.action-panel button.success'); await act(a2, dis, 'Sanction');
  await cu.goto(B + dis); await cu.selectOption('#dm', 'E-waste recycler'); await cu.fill('#dd', plus(0)); await submit(cu, 'form:has(#dm) button'); ck((await text(cu)).includes('has been wiped'), 'disposal needs the data-wipe confirmation');
  await cu.selectOption('#dm', 'E-waste recycler'); await cu.fill('#dd', plus(0)); await cu.check('input[name="Input.DataWiped"]'); await submit(cu, 'form:has(#dm) button'); ck((await text(cu)).includes('Closed'), 'disposal recorded');

  // ---- administrator: settings, import twice, match, verification
  const ad = await as('admin');
  await ad.goto(B + '/Assets/Settings'); await shot(ad, 'a8-settings');
  await ad.locator('tr', { hasText: 'JNK' }).locator('select').selectOption({ label: 'Jammu' }); await submit(ad, 'button:has-text("Save site codes")');
  const head = 'AssetTag,AssetType,Description,SerialNoSuggested,OwnerOrg,SiteCode,SiteName,HolderType,HolderName,HolderGroup,Status,Condition,Vendor,PurchaseDate,PurchaseValue,NetValue,FullyDepreciated,Remarks,SourceRef,ReviewNeeded\n';
  const csv = head + 'TST1000001,Laptop,Test laptop one,TSN0000001,NABCONS,DEL,Delhi,Employee,Shri Arjun  Mehta,,Issued,Working,Vendor,2024-01-05,60000,20000.5,False,,Master row 2,\n' +
    'TST1000002,Desktop,Test desktop,TSN0000002,NABCONS,JNK,Jammu,Unknown,,,To verify,Not recorded,Vendor,2019-01-05,50000,2500,True,,Master row 3,Holder not recorded\n' +
    ',All-in-one,Test all-in-one,TSN0000002,NABCONS,Leh,Leh,Employee,Someone Unknown,,To verify,Not recorded,,,,,,,Master row 4,No asset tag\n';
  fs.writeFileSync(OUT + '/assets.csv', csv);
  const imp = async () => { await ad.goto(B + '/Assets/Import'); await ad.setInputFiles('#f1', OUT + '/assets.csv'); await submit(ad, 'form:has(#f1) button'); };
  await imp(); ck((await text(ad)).includes('3 new'), 'import preview'); await shot(ad, 'a9-import'); await submit(ad, 'button:has-text("Import")'); ck((await text(ad)).includes('3 asset(s) added'), 'imported');
  await imp(); ck((await text(ad)).includes('3 unchanged'), 'the same file again changes nothing');
  await ad.goto(B + '/Assets/Match'); await shot(ad, 'a10-match'); await submit(ad, 'button:has-text("Confirm the chosen")');
  await ad.goto(B + '/Assets/Register?Q=TST1000001'); ck(/Arjun Mehta/.test(await ad.locator('table').innerText()) && !/not matched/.test(await ad.locator('table').innerText()), 'confirmed holder is linked to the directory');
  await ad.goto(B + '/Assets/Verification'); await ad.fill('#t', 'First verification'); await ad.fill('#d', plus(30)); await submit(ad, 'button:has-text("Open")');
  await cu.goto(B + '/Assets/Verification'); await submit(cu, 'a:has-text("First verification")'); ck(await cu.locator('a:has-text("Record what was found")').count() === 2, 'the first cycle covers the assets to verify');
  await submit(cu, 'tr:has-text("TST1000002") a:has-text("Record what was found")'); await cu.selectOption('#vf', 'store'); await cu.selectOption('#vc', 'Working'); await submit(cu, 'form:has(#vf) button'); ck((await text(cu)).includes('In stock'), 'what was found is recorded');
  await ad.goto(B + '/Assets/Access'); await shot(ad, 'a11-access'); await ad.goto(B + '/Assets'); await shot(ad, 'a12-dashboard'); ck(await ad.locator('.stat').count() >= 9, 'dashboard tiles');

  // ---- every page opens for the roles that have it; exports
  const co = await as('coo');
  for (const u of ['/Assets', '/Assets/Register', '/Assets/Stock', '/Assets/Requests?view=all', '/Assets/Exits', '/Assets/Verification', '/Assets/Consumables', '/Assets/Reports']) ck(await status(co, u) === 200, 'viewer opens ' + u);
  for (const u of ['/Assets/Register?handler=Export', '/Assets/Register?handler=Export&by=employee', '/Assets/Reports?handler=Requests&kind=purchase', '/Assets/Reports?handler=Requests&kind=disposal', `/Assets/Reports?handler=Movements&from=${plus(-1)}&to=${plus(0)}`])
    ck((await download(co, u)).slice(0, 2).toString() === 'PK', 'export ' + u);
  ck(!(await (await co.goto(B + item)).text()).includes('Send to another office'), 'viewer cannot act');
  ck(await status(await as('bdu'), req) === 404 , 'unrelated staff get 404 for a request');
  const ph = await as('staff', { width: 390, height: 800 }); await ph.goto(B + '/Assets/Mine'); ck(await ph.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'My assets fits a phone'); await shot(ph, 'a13-phone');
  ck(errs.length === 0, 'no console or CSP errors ' + errs.slice(0, 3).join(' | '));
  await b.close(); console.log(f ? `${f} FAILED` : 'ALL PASSED'); process.exit(f ? 1 : 0);
})().catch(e => { console.log('FAIL Error ' + e.message.slice(0, 600)); process.exit(1); });
