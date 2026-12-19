#!/usr/bin/env python3
"""Offline OOXML structural/visual checks for samples/CryptoRtd-Sample.xlsx (stdlib only)."""
import os
import re
import sys
import zipfile
import xml.etree.ElementTree as ET

NS = {'m': 'http://schemas.openxmlformats.org/spreadsheetml/2006/main',
      'r': 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'}

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SAMPLE = os.path.join(REPO, 'samples', 'CryptoRtd-Sample.xlsx')
checks = []

def check(name, cond, detail=''):
    checks.append((name, bool(cond), detail))
    print(('PASS ' if cond else 'FAIL ') + name + ((' :: ' + detail) if detail else ''))

with zipfile.ZipFile(SAMPLE) as z:
    names = z.namelist()
    wb_xml = z.read('xl/workbook.xml').decode('utf-8')
    wb = ET.fromstring(wb_xml)
    rels = ET.fromstring(z.read('xl/_rels/workbook.xml.rels'))
    relmap = {r.attrib['Id']: r.attrib['Target'] for r in rels}
    sheets = []
    for s in wb.find('m:sheets', NS):
        rid = s.attrib['{http://schemas.openxmlformats.org/officeDocument/2006/relationships}id']
        target = relmap[rid]
        if target.startswith('/'):
            target = target.lstrip('/')
        elif not target.startswith('xl/'):
            target = 'xl/' + target
        sheets.append((s.attrib['name'], target))
    shared = []
    if 'xl/sharedStrings.xml' in names:
        sst = ET.fromstring(z.read('xl/sharedStrings.xml'))
        for si in sst.findall('m:si', NS):
            shared.append(''.join(t.text or '' for t in si.iter('{%s}t' % NS['m'])))
    styles = ET.fromstring(z.read('xl/styles.xml'))
    custom_fmt = {}
    nfs = styles.find('m:numFmts', NS)
    if nfs is not None:
        for nf in nfs:
            custom_fmt[int(nf.attrib['numFmtId'])] = nf.attrib['formatCode']
    builtin_fmt = {0: 'General', 1: '0', 2: '0.00', 3: '#,##0', 4: '#,##0.00',
                   9: '0%', 10: '0.00%', 22: 'm/d/yy h:mm', 49: '@'}
    xfs = styles.find('m:cellXfs', NS)
    style_fmt = []
    style_wrap = []
    style_halign = []
    style_valign = []
    if xfs is not None:
        for xf in xfs:
            fid = int(xf.attrib.get('numFmtId', '0'))
            style_fmt.append(custom_fmt.get(fid, builtin_fmt.get(fid, str(fid))))
            al = xf.find('m:alignment', NS)
            style_wrap.append(al is not None and al.attrib.get('wrapText') == '1')
            style_halign.append(al.attrib.get('horizontal') if al is not None else None)
            style_valign.append(al.attrib.get('vertical') if al is not None else None)

    def parse_sheet(path):
        root = ET.fromstring(z.read(path))
        cells = {}
        for c in root.iter('{%s}c' % NS['m']):
            ref = c.attrib['r']
            t = c.attrib.get('t')
            f = c.find('m:f', NS)
            v = c.find('m:v', NS)
            raw = v.text if v is not None else None
            value = None
            if t == 's' and raw is not None:
                value = shared[int(raw)]
            elif t == 'inlineStr':
                is_ = c.find('m:is', NS)
                value = ''.join(x.text or '' for x in is_.iter('{%s}t' % NS['m'])) if is_ is not None else ''
            elif t == 'str':
                value = raw
            elif t == 'b':
                value = raw == '1'
            elif t == 'e':
                value = '#ERROR:' + str(raw)
            elif raw is not None:
                try:
                    value = float(raw) if ('.' in raw or 'e' in raw.lower()) else int(raw)
                except ValueError:
                    value = raw
            fmt = 'General'
            wrap = False
            halign = None
            valign = None
            if 's' in c.attrib:
                idx = int(c.attrib['s'])
                if idx < len(style_fmt):
                    fmt = style_fmt[idx]
                if idx < len(style_wrap):
                    wrap = style_wrap[idx]
                    halign = style_halign[idx]
                    valign = style_valign[idx]
            cells[ref] = {'t': t, 'f': f, 'v': value, 'fmt': fmt, 'raw': raw, 'cm': c.attrib.get('cm'), 'attrs': c.attrib,
                          'wrap': wrap, 'halign': halign, 'valign': valign}
        cols = {}
        cols_el = root.find('m:cols', NS)
        if cols_el is not None:
            for col in cols_el:
                mn = int(col.attrib.get('min', 0)); mx = int(col.attrib.get('max', 0))
                w = float(col.attrib.get('width', 0))
                for i in range(mn, mx + 1):
                    cols[i] = w
        def colnum(letter):
            n = 0
            for ch in letter:
                n = n * 26 + ord(ch) - 64
            return n
        def field_value(ref, fmt=False):
            c = cells.get(ref, {})
            return c.get('fmt') if fmt else c.get('v')
        merged = [m.attrib['ref'] for m in root.iter('{%s}mergeCell' % NS['m'])]
        view = root.find('m:sheetViews/m:sheetView', NS)
        freeze = root.find('m:sheetViews/m:sheetView/m:pane', NS)
        page = root.find('m:pageSetup', NS)
        pagepr = root.find('m:sheetPr/m:pageSetUpPr', NS)
        return {'root': root, 'cells': cells, 'cols': cols, 'merged': merged,
                'freeze': freeze, 'page': page, 'pagepr': pagepr, 'value': field_value,
                'tabSelected': view is not None and view.attrib.get('tabSelected') == '1'}

    parsed = {name: parse_sheet(path) for name, path in sheets}
    xml_blob = {n: z.read(n).decode('utf-8', 'ignore') for n in names if n.endswith(('.xml', '.rels'))}
    styles_blob = z.read('xl/styles.xml').decode('utf-8')

check('sample has 4 sheets in expected order',
      [n for n, _ in sheets] == ['Binance RTD', 'Coinbase RTD', 'Binance Futures RTD', 'Historico UDF'],
      str([n for n, _ in sheets]))
check('workbook activeTab is first sheet (Binance RTD)',
      ('activeTab="0"' in wb_xml) or ('activeTab=' not in wb_xml), '')
check('workbook fullCalcOnLoad=1 and no absPath/local paths',
      'fullCalcOnLoad="1"' in wb_xml and 'absPath' not in wb_xml and 'C:\\' not in wb_xml,
      '')
check('no externalLinks parts or local user paths in package XML',
      not any(n.startswith('xl/externalLinks/') for n in names) and
      not any(('C:\\' in v) for v in xml_blob.values()), '')
all_text = '\n'.join(
    str(c.get('v')) for info in parsed.values() for c in info['cells'].values()
    if isinstance(c.get('v'), str))
check('no forbidden 000,000,000 number format', '000,000,000' not in styles_blob, '')
check('Portuguese accents present (Cotações/Fórmula/Histórico)',
      'Cotações' in all_text and 'Fórmula' in all_text and 'Histórico' in all_text, '')

rtd_live = 0
rtd_text_col = 0
now_formulas = 0
for sheet_name in ('Binance RTD', 'Coinbase RTD', 'Binance Futures RTD'):
    info = parsed[sheet_name]
    cells = info['cells']
    val = info['value']
    bad_c = []
    for ref, c in cells.items():
        m = re.match(r'^C(\d+)$', ref)
        if not m:
            continue
        r = int(m.group(1))
        if r < 7:
            continue
        if c['t'] in ('s', 'inlineStr') and c['f'] is None and isinstance(c['v'], str) and c['v'].startswith('=RTD'):
            rtd_text_col += 1
        else:
            bad_c.append(ref + ':' + str(c['t']) + ':' + str(c['v'])[:40])
    for ref, c in cells.items():
        m = re.match(r'^B(\d+)$', ref)
        if not m:
            continue
        r = int(m.group(1))
        if r < 7:
            continue
        if c['f'] is not None:
            ftxt = c['f'].text or ''
            if 'RTD("crypto"' in ftxt:
                if ftxt.startswith('=RTD') or True:
                    pass
                if '$B$4' not in ftxt and 'CLOCK' not in ftxt:
                    bad_c.append(ref + ':does-not-use-$B$4:' + ftxt)
                if '$B$4' in ftxt or 'CLOCK' in ftxt:
                    rtd_live += 1
                if c['f'].attrib.get('t') == 'array':
                    bad_c.append(ref + ':array-formula')
            elif ftxt.upper() == 'NOW()' or ftxt.startswith('NOW('):
                now_formulas += 1
    check(sheet_name + ': formula text column is static string (no live RTD)',
          len(bad_c) == 0, '; '.join(bad_c[:5]))
    check(sheet_name + ': protected-view guidance visible in A5',
          isinstance(val('A5'), str) and 'Modo de Exibição Protegido' in val('A5') and 'Habilitar Edição' in val('A5'),
          str(val('A5'))[:80])
    check(sheet_name + ': banner/input styling + merges/freeze/page setup',
          'A1:C1' in info['merged'] and 'A2:C2' in info['merged'] and 'A5:C5' in info['merged'] and
          info['freeze'] is not None and info['freeze'].attrib.get('state') == 'frozen' and
          info['page'] is not None and info['page'].attrib.get('orientation') == 'landscape',
          'freeze=' + (info['freeze'].attrib.get('state') if info['freeze'] is not None else 'none'))
    now_formula_here = any((c.get('f') is not None and (c['f'].text or '').upper().startswith('NOW(')) for c in cells.values())
    check(sheet_name + ': bottom note and NOW formula present', now_formula_here and isinstance(val('A33') or val('A25') or val('A27'), str), '')
    # all NOW cells have date/time format
    for ref, c in cells.items():
        if c['f'] is not None and (c['f'].text or '').upper().startswith('NOW('):
            check(sheet_name + ': ' + ref + ' NOW format date/time', 'y' in c['fmt'].lower() and ('h' in c['fmt'].lower()), c['fmt'])

check('live RTD formula count reduced from 110 to 55 (C columns static)', rtd_live == 55 and rtd_text_col == 55,
      'live=%d textC=%d' % (rtd_live, rtd_text_col))
check('3 NOW formulas (one per RTD sheet) formatted as date/time', now_formulas == 3, 'count=%d' % now_formulas)
check('Binance PRICE% uses percent format', '%' in parsed['Binance RTD']['value']('B20', fmt=True), parsed['Binance RTD']['value']('B20', fmt=True))
check('Futures PRICE% uses percent format', '%' in parsed['Binance Futures RTD']['value']('B20', fmt=True), parsed['Binance Futures RTD']['value']('B20', fmt=True))
check('Binance CLOCK uses date/time format', 'y' in parsed['Binance RTD']['value']('B29', fmt=True).lower(), parsed['Binance RTD']['value']('B29', fmt=True))
check('Coinbase TIME uses date/time format', 'y' in parsed['Coinbase RTD']['value']('B20', fmt=True).lower(), parsed['Coinbase RTD']['value']('B20', fmt=True))
check('Futures NEXT_FUNDING_TIME uses date/time format', 'y' in parsed['Binance Futures RTD']['value']('B11', fmt=True).lower(), parsed['Binance Futures RTD']['value']('B11', fmt=True))

udf = parsed['Historico UDF']
ucells = udf['cells']
val = udf['value']
check('UDF sheet Protected View guidance + dynamic formulas instructions present',
      isinstance(val('A4'), str) and 'Habilitar Edição' in val('A4') and isinstance(val('A8'), str) and
      'derramam' in val('A8') and 'Ctrl+Shift+Enter' in val('A8'), str(val('A4'))[:60])
f_b10 = (ucells.get('B10', {}).get('f').text if ucells.get('B10', {}).get('f') is not None else None)
f_j10 = (ucells.get('J10', {}).get('f').text if ucells.get('J10', {}).get('f') is not None else None)
b10f = ucells.get('B10', {}).get('f'); j10f = ucells.get('J10', {}).get('f')
meta_ok = ('xl/metadata.xml' in names and b'dynamicArrayProperties' in xml_blob.get('xl/metadata.xml', '').encode('utf-8', 'ignore') and
           'sheetMetadata' in xml_blob.get('xl/_rels/workbook.xml.rels', ''))
array_cells = [ref for ref, c in ucells.items() if c.get('f') is not None and c['f'].attrib.get('t') == 'array']
check('UDF B6/B7 inputs and dynamic-array formulas at B10/J10 (cm=1 + metadata, spills 7 cols)',
      val('B6') == 'BTCUSDT' and val('B7') == 10 and
      f_b10 == 'CRYPTORTD_HISTORY($B$6,$B$7)' and f_j10 == 'CRYPTORTD_HISTORY_VOLATILE($B$6,$B$7)' and
      b10f is not None and b10f.attrib.get('t') == 'array' and b10f.attrib.get('ref') == 'B10:H20' and
      j10f is not None and j10f.attrib.get('t') == 'array' and j10f.attrib.get('ref') == 'J10:P20' and
      ucells.get('B10', {}).get('cm') == '1' and ucells.get('J10', {}).get('cm') == '1' and
      array_cells == ['B10', 'J10'] and meta_ok,
      'B10=%r ref=%r cm=%r J10ref=%r meta=%s arrays=%s' % (
          f_b10, b10f.attrib.get('ref') if b10f is not None else None,
          ucells.get('B10', {}).get('cm'), j10f.attrib.get('ref') if j10f is not None else None, meta_ok, array_cells))
check('UDF columns B..H and J..P wide enough / readable formats + freeze',
      all(udf['cols'].get(i, 0) >= 12 for i in list(range(2, 9)) + list(range(10, 17))) and
      udf['cols'].get(2, 0) >= 12 and udf['cols'].get(6, 0) >= 18 and
      udf['cols'].get(10, 0) >= 12 and udf['cols'].get(14, 0) >= 18 and
      udf['freeze'] is not None and udf['freeze'].attrib.get('state') == 'frozen' and
      ucells.get('C11', {}).get('fmt') == '0' and 'y' in ucells.get('F11', {}).get('fmt', '').lower() and
      'y' in ucells.get('N11', {}).get('fmt', '').lower(),
      'cols=' + str({i: udf['cols'].get(i) for i in (2, 3, 4, 5, 6, 7, 8, 10, 14)}))
check('no cached error cells and 60 live formulas total',
      not any(c.get('t') == 'e' for info in parsed.values() for c in info['cells'].values()) and
      rtd_live + now_formulas + 2 == 60, 'rtd=%d now=%d' % (rtd_live, now_formulas))
rtd_names = ('Binance RTD', 'Coinbase RTD', 'Binance Futures RTD')
check('only first sheet tab selected, all sheets visible and activeTab=first',
      parsed['Binance RTD']['tabSelected'] and
      not any(parsed[n]['tabSelected'] for n in list(rtd_names[1:]) + ['Historico UDF']) and
      all(s.attrib.get('state', 'visible') == 'visible' for s in wb.find('m:sheets', NS)) and
      ('activeTab="0"' in wb_xml or 'activeTab=' not in wb_xml),
      str([(n, parsed[n]['tabSelected']) for n in parsed]))
check('all formula cells have no cached values (no stale cache)',
      all(c['f'] is None or c['raw'] in (None, '') for info in parsed.values() for c in info['cells'].values()), '')
def is_bad_sentinel(t):
    return bool(re.match(r'^#(?:REF!|VALUE!|NAME\?|DIV/0!|N/A|NUM!|NULL!)$', t)) or '###' in t
check('no cached error or ### sentinel values',
      not any(c.get('t') == 'e' for info in parsed.values() for c in info['cells'].values()) and
      not any(is_bad_sentinel(str(c.get('v'))) for info in parsed.values() for c in info['cells'].values()
              if isinstance(c.get('v'), str)), '')
check('no hyperlinks or external relationships in package XML',
      not any(n.startswith('xl/externalLinks/') for n in names) and
      not any('<hyperlink' in v for k, v in xml_blob.items() if k.startswith('xl/worksheets/')) and
      not any('TargetMode="External"' in v or "TargetMode='External'" in v
              for k, v in xml_blob.items() if k.endswith('.rels')) and
      'absPath' not in wb_xml, '')
check('RTD sheets readable widths and wrapped guidance/banner/header',
      all(parsed[n]['cols'].get(1, 0) >= 25 and parsed[n]['cols'].get(2, 0) >= 20 and
          parsed[n]['cols'].get(3, 0) >= 60 and parsed[n]['cells'].get('A5', {}).get('wrap') and
          parsed[n]['cells'].get('A1', {}).get('wrap') and parsed[n]['cells'].get('A2', {}).get('wrap')
          for n in rtd_names),
      str({n: (parsed[n]['cols'].get(1), parsed[n]['cols'].get(2), parsed[n]['cols'].get(3)) for n in rtd_names}))
check('UDF guidance/banner/header wrapped and landscape fit-to-width',
      ucells.get('A4', {}).get('wrap') and ucells.get('A8', {}).get('wrap') and ucells.get('A1', {}).get('wrap') and
      udf['page'] is not None and udf['page'].attrib.get('orientation') == 'landscape' and
      udf['page'].attrib.get('fitToWidth') == '1' and
      udf['pagepr'] is not None and udf['pagepr'].attrib.get('fitToPage') == '1',
      'A4wrap=%r A8wrap=%r page=%r' % (ucells.get('A4', {}).get('wrap'), ucells.get('A8', {}).get('wrap'),
                                       udf['page'].attrib if udf['page'] is not None else None))
check('ID/trade/funding/UDF numeric formats (0, #,##0, 0.00000000, date-time)',
      parsed['Binance RTD']['value']('B14', fmt=True) == '#,##0' and
      parsed['Binance RTD']['value']('B17', fmt=True) == '0' and
      parsed['Coinbase RTD']['value']('B19', fmt=True) == '0' and
      parsed['Binance Futures RTD']['value']('B10', fmt=True) == '0.00000000' and
      ucells.get('C11', {}).get('fmt') == '0' and
      'y' in ucells.get('F11', {}).get('fmt', '').lower() and
      'y' in ucells.get('N11', {}).get('fmt', '').lower(),
      'B14=%r B17=%r C19=%r F10=%r' % (
          parsed['Binance RTD']['value']('B14', fmt=True),
          parsed['Binance RTD']['value']('B17', fmt=True),
          parsed['Coinbase RTD']['value']('B19', fmt=True),
          parsed['Binance Futures RTD']['value']('B10', fmt=True)))

failed = [c for c in checks if not c[1]]
print('SUMMARY PASS=%d FAIL=%d SKIP=0' % (len(checks) - len(failed), len(failed)))
sys.exit(1 if failed else 0)
