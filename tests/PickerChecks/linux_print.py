"""Drive the GTK print portal on an ephemeral hosted desktop."""
import os, subprocess as sp, sys, time
from pathlib import Path
import cups
import gi
from PIL import Image

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi as A

out = Path(sys.argv[1])
if not __debug__:
    raise SystemExit('Assertions required')
assert os.environ['GITHUB_ACTIONS'] == 'true' and os.environ['RUNNER_ENVIRONMENT'] == 'github-hosted'
assert os.environ['CUPS_SERVER'] == '/run/cups/cups.sock'
def report(kind, error, tb):
    import traceback
    print("::error::" + " ".join("".join(traceback.format_exception(kind,error,tb))[-520:].split()))
    sys.__excepthook__(kind,error,tb)
sys.excepthook = report
c = cups.Connection()
A.init()


def queues():
    assert c.getDefault() == 'FlyPinDefault'
    assert {k: v['device-uri'] for k, v in c.getPrinters().items()} == {
        q: 'file:/dev/null' for q in ('FlyPinDefault', 'FlyPinOther')}


def jobs():
    return c.getJobs(which_jobs='all')


def children(obj):
    return [obj.get_child_at_index(i) for i in range(obj.get_child_count())]


def tree(obj):
    if obj:
        yield obj
        for child in children(obj):
            yield from tree(child)


def wait(fn, seconds=8):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        result = fn()
        if result:
            return result
        time.sleep(.15)
    raise RuntimeError('timeout at line ' + str(sys._getframe(1).f_lineno))


def find(name, role):
    return next((o for o in tree(dialog) if o.get_role_name() == role and o.get_name() == name), None)


def state(o, flag):
    return o.get_state_set().contains(getattr(A.StateType, flag))


def click(o):
    assert o and state(o, 'SENSITIVE') and o.do_action(0), str(o)
    time.sleep(.35)


def inspect_dialog():
    return '|'.join(o.get_role_name() + ':' + str(o.get_name()) for o in tree(dialog)
                    if o.get_role_name() in ['dialog', 'table cell', 'push button', 'page tab', 'combo box'])


def locate():
    for app in children(A.get_desktop(0)):
        if app and Path('/proc/%s/exe' % app.get_process_id()).resolve().name == 'xdg-desktop-portal-gtk':
            for win in children(app):
                if win.get_role_name() == 'dialog':
                    return win


def choose_page(entry):
    tabs = [o for o in tree(dialog) if o.get_role_name() == 'page tab']
    tab = next(o for o in tabs if o.get_name() == 'Page Setup')
    assert tab.get_parent().select_child(tab.get_index_in_parent())
    time.sleep(.4)

    def combos():
        return [o for o in tree(tab) if o.get_role_name() == 'combo box']

    def select(label, target):
        for box in combos():
            options = [o for o in tree(box) if o.get_role_name() in ('menu item', 'radio menu item')]
            match = next((o for o in options if o.get_name() in target), None)
            if match:
                assert box.select_child(match.get_index_in_parent())
                time.sleep(.45)
                print(label + ' selected ' + str(box.get_name()))
                return
        raise AssertionError([(box.get_name(), [x.get_name() for x in tree(box)][:22]) for box in combos()])

    select('paper', ('US Letter', 'Letter'))
    select('direction', ('Landscape' if entry == 'pin' else 'Portrait',))


def run(entry, cancel, attempt=1):
    global dialog
    queues()
    before = jobs()
    root = out / (entry + ('-cancel' if cancel else '-ok') + str(attempt))
    env = dict(os.environ, FLYPIN_CHECK_INCREMENT='hosted-print', FLYPIN_PRINT_ENTRY=entry.split('-')[0],
               FLYPIN_PRINT_LOCAL='1')
    with root.with_suffix('.log').open('w') as log:
        p = sp.Popen(['dotnet', 'artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll', root],
                     env=env, stdout=log, stderr=sp.STDOUT)
        dialog = None
        try:
            dialog = wait(locate, 12)
            cell = wait(lambda: find('FlyPinOther', 'table cell'))
            table = cell.get_parent()
            row = table.get_row_at_index(cell.get_index_in_parent())
            assert table.add_row_selection(row)
            time.sleep(.4)
            assert table.is_row_selected(row)
            button = wait(lambda: find('Print', 'push button'))
            wait(lambda: state(button, 'SENSITIVE'))
            if not cancel and entry != 'pin-default':
                choose_page(entry)
                assert table.is_row_selected(row) and cell.get_name() == 'FlyPinOther'
            assert jobs() == before
            queues()
            click(find('Cancel', 'push button') if cancel else button)
            assert p.wait(12) == 0 and (root / 'checks.txt').read_text().strip().endswith('PASS')
            time.sleep(.6)
            if cancel:
                assert jobs() == before
                print('::notice::' + entry + ' changed queue, cancelled, zero new jobs')
                return
            ids = wait(lambda: jobs().keys() - before.keys(), 12)
            assert len(ids) == 1
            job = ids.pop()
            info = c.getJobAttributes(job)
            assert info['job-printer-uri'].endswith('/FlyPinOther'), str(info['job-printer-uri'])
            pdf = root / 'job.pdf'
            pdf.write_bytes(sp.check_output(['sudo', '-n', 'cat', '/var/spool/cups/d%05d-001' % job]))
            details = sp.check_output(['pdfinfo', pdf], text=True)
            assert next(l for l in details.splitlines() if l.startswith('Pages:')).split()[1] == '1'
            sp.run(['pdftoppm', '-scale-to', '320', '-png', '-singlefile', pdf, root / 'page'], check=True)
            im = Image.open(root / 'page.png').convert('RGB')
            rgb = im.getpixel((im.width // 2, im.height // 2))
            print(f'::notice::{entry} job {job} FlyPinOther page {im.size} center {rgb}')
            assert (im.width > im.height) == (entry == 'pin')
            assert abs(min(im.size) - (227 if entry == 'pin-default' else 247)) <= 1
            entry = entry.split('-')[0]
            assert rgb == dict(selection=(0, 0, 255), board=(255, 0, 0), pin=(0, 255, 255))[entry]
        except Exception as ex:
            log.flush()
            print('::notice::' + sp.getoutput("sudo -n tail -n 8 /var/log/cups/access_log").replace('\n', ' ')[-720:])
            trace = (out / 'print.log').read_text()
            print('::notice::portal last messages ' + ' '.join(
                l.strip().split('member=')[-1] for l in trace.splitlines()
                if 'member=' in l or 'uint32' in l)[-400:])
            print('::notice::' + sp.getoutput("lpstat -W all -o").replace('\n', ' ')[:400])
            print('::notice::' + sp.getoutput("sudo -n tail -n 6 /var/log/cups/error_log").replace('\n', ' ')[:500])
            try:
                summary = inspect_dialog() if dialog else str([a.get_name() for a in children(A.get_desktop(0))])
            except Exception:
                summary = 'dialog closed'
            err = root / 'error.txt'
            extra = err.read_text() if err.exists() else root.with_suffix('.log').read_text()
            import traceback
            print('::error::' + ' '.join((traceback.format_exc()[-350:] + summary[:600] + extra[-400:]).split()))
            raise
        finally:
            if p.poll() is None:
                p.kill()
                p.wait()


for number in range(1, 4):
    run('pin', False, number)
