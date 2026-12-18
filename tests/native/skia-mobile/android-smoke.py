"""Use Android's real input stack and accessibility dump against an installed SkiaMobile APK."""
import pathlib, re, subprocess, time, xml.etree.ElementTree as ET
adb = str(pathlib.Path.home() / 'Library/Android/sdk/platform-tools/adb')
package = 'org.dotnative.skiamobile'

def run(*args):
    return subprocess.check_output([adb, *args], text=True)

def nodes():
    run('shell', 'uiautomator', 'dump', '/sdcard/skia-smoke.xml')
    return list(ET.fromstring(run('shell', 'cat', '/sdcard/skia-smoke.xml')).iter('node'))

def find(label):
    for node in nodes():
        if node.get('text') == label or node.get('content-desc') == label:
            return node
    raise AssertionError('Accessibility node missing: ' + label)

def tap(label):
    n = find(label)
    x1, y1, x2, y2 = map(int, re.findall(r'\d+', n.get('bounds')))
    run('shell', 'input', 'tap', str((x1+x2)//2), str((y1+y2)//2))
    time.sleep(.3)

run('shell', 'am', 'force-stop', package)
run('shell', 'am', 'start', '-n', package + '/com.dotnative.runtime.NativeHost')
time.sleep(2)
tap('Increment')
find('Count: 1')
tap('Email')
run('shell', 'input', 'text', 'hello@example.com')
run('shell', 'input', 'keyevent', '66')
time.sleep(.4)
find('Submitted: hello@example.com')
run('shell', 'input', 'keyevent', '4')
tap('Password')
run('shell', 'input', 'text', 'secret123')
time.sleep(.3)
password = find('Password')
assert password.get('password') == 'true' and password.get('text') != 'secret123'
run('shell', 'input', 'keyevent', '4')
tap('Notes')
run('shell', 'input', 'text', 'ab')
run('shell', 'input', 'keyevent', '66')
run('shell', 'input', 'text', 'cd')
run('shell', 'input', 'keyevent', '4')
time.sleep(.3)
find('Notes length: 5')
run('shell', 'input', 'keyevent', '3')
run('shell', 'am', 'start', '-n', package + '/com.dotnative.runtime.NativeHost')
time.sleep(.5)
find('Count: 1')
run('shell', 'input', 'swipe', '500', '1800', '500', '500', '600')
time.sleep(.4)
tap('Bottom button')
print('PASS Android GPU host: accessibility, click, keyboard submit, secure input, multiline, resume and scrolling')
