"""C# sürümünü, eski sürümün gerçek protokol kodunun (zil_takip/remote_control.py) karşısında sınar.
Android uygulaması da aynı protokolü konuşur. Kullanım: python interop_test.py <Tests.exe> <zil_takip klasörü>"""
import json, os, queue, socket, subprocess, sys, tempfile, threading, time

exe, src = sys.argv[1], sys.argv[2]
os.environ["APPDATA"] = tempfile.mkdtemp()
sys.path.insert(0, src)
import remote_control as rc

CS_UDP, CS_TCP, PY_UDP, PY_TCP = 48601, 48602, 48701, 48702
failed = 0
def check(name, actual, expected=True):
    global failed
    ok = actual == expected
    failed += not ok
    print(("OK   " if ok else "HATA ") + name + ("" if ok else f"\n       beklenen: {expected!r}\n       gelen:    {actual!r}"), flush=True)

# ---- C# ucu ----
p = subprocess.Popen([exe, "serve", str(CS_UDP), str(CS_TCP), str(PY_UDP)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8")
answers, events = queue.Queue(), []
def reader():
    for line in p.stdout:
        m = json.loads(line)
        (answers.put(m) if {"result", "error", "ready"} & m.keys() else events.append(m))
threading.Thread(target=reader, daemon=True).start()
def cs(cmd, timeout=45):
    p.stdin.write(cmd + "\n"); p.stdin.flush()
    m = answers.get(timeout=timeout)
    return m.get("result", m.get("error"))
answers.get(timeout=20)

# ---- Python ucu ----
rings, py_cfg, applied, decide_with = [], {"entries": [], "volume": 1.0, "start_on_boot": True}, [], [True]
def start_py(devices=()):
    rc.PAIRING_UDP_PORT, rc.CONTROL_TCP_PORT = PY_UDP, PY_TCP
    m = rc.RemoteControlManager(lambda: py_cfg, applied.append, rings.append, lambda: rings.append("STOP"),
                                lambda n, d: d(decide_with[0]), lambda s: None, device_name="Eski Uç", initial_paired_devices=list(devices))
    m.start()
    rc.PAIRING_UDP_PORT = CS_UDP  # bundan sonra gönderilen yayınlar C# ucuna gitsin
    return m
py = start_py()
quiet = lambda s: None

try:
    # Telefon -> bilgisayar
    peer = py.pair_with_code(cs("code"), quiet)
    check("telefon kodla bilgisayara bağlanır", peer and peer.name, "CSharp PC")
    check("aynı kod ikinci kez geçmez", cs("devices")[0]["Name"], "Eski Uç")
    check("zil çal", (py.send_command(peer, {"cmd": "ring_now", "sound": None}), {"ring": "varsayılan"} in events), ({"ok": True}, True))
    check("çalınamayan zil hata döner", py.send_command(peer, {"cmd": "ring_now", "sound": "yok"})["ok"], False)
    check("yangın", (py.send_command(peer, {"cmd": "fire_button"})["ok"], {"fire": "Eski Uç"} in events), (True, True))
    check("durdur", (py.send_command(peer, {"cmd": "stop"})["ok"], {"stopped": True} in events), (True, True))
    data = py.send_command(peer, {"cmd": "get_config"})["data"]
    check("ayar oku (Türkçe karakter)", data["entries"][0]["label"], "Zil ğüş")
    phone = {k: v for k, v in data.items() if k not in ("output_device", "minimize_to_tray", "start_with_windows")}
    phone["entries"][0]["time"] = "10:15"
    check("ayar yaz", py.send_command(peer, {"cmd": "set_config", "config": phone}), {"ok": True})
    c = cs("cfg"); check("ayar uygulanır, hoparlör seçimi korunur", (c["entries"][0]["time"], c["output_device"]), ("10:15", "Amfi"))
    check("bozuk ayar reddedilir", py.send_command(peer, {"cmd": "set_config", "config": {"entries": "bozuk"}})["ok"], False)
    check("bozuk ayar sonrası eskisi durur", cs("cfg")["entries"][0]["time"], "10:15")
    check("ayarları kodla al (eski uç alır)", (py.request_config_export(cs("export"), quiet) or [None])[0], "CSharp PC")

    # Bilgisayar -> telefon
    check("bilgisayar telefona zil çaldırır", (cs('send {"cmd":"ring_now","sound":null}')["ok"], rings[-1:]), (True, [None]))
    check("bilgisayar telefonun ayarını okur", cs('send {"cmd":"get_config"}')["data"]["start_on_boot"], True)
    check("bilgisayar koda bağlanır", cs("pair " + py.generate_code()), "Eski Uç")
    check("iki yönlü eşleşmede ilk anahtar da geçerli kalır", (py._locate(peer) is not None, len(cs("devices"))), (True, 2))
    check("ayarları kodla al (C# alır)", (cs("import " + py.generate_export_code({"volume": 0.3})) or {}).get("volume"), 0.3)

    # Canlı konuşma: telefonun (TalkSession.kt) yaptığının aynısı
    def talk(token):
        t = socket.create_connection(("127.0.0.1", CS_TCP), 5); f = t.makefile("rb")
        t.sendall(json.dumps({"type": "auth", "token": token}).encode() + b"\n"); auth = json.loads(f.readline())
        if auth["ok"]: t.sendall(b'{"type":"cmd","cmd":"talk"}\n'); auth = json.loads(f.readline())
        return t, auth
    t, ok = talk("yabanci"); t.close(); check("eşleşmemiş cihaz konuşamaz", ok["ok"], False)
    t, ok = talk(peer.token); pcm = bytes(i * 7 % 251 for i in range(640)) * 50
    for i in range(0, len(pcm), 640): t.sendall(pcm[i:i + 640]); time.sleep(.01)
    t.close(); time.sleep(.5)
    check("canlı ses eksiksiz ulaşır", (ok["ok"], {"talk": "bitti", "total": len(pcm), "sum": sum(pcm)} in events), (True, True))
    t, ok = talk(peer.token); t.sendall(pcm); time.sleep(3.6)
    check("kopan telefonun konuşması 3 sn'de kapanır", any(e.get("talk") == "koptu" for e in events)); t.close()
    check("konuşmadan sonra komutlar çalışır", py.send_command(peer, {"cmd": "ping"})["ok"])

    # Süreklilik
    n = len(rings); cs("badip"); r = cs('send {"cmd":"ring_now","sound":null}')
    check("IP değişince bulup yeniden bağlanır, zil bir kez çalar", (r["ok"], len(rings) - n), (True, 1))

    code = cs("code"); cs("approve 0")
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.sendto(json.dumps({"type": "pair_request", "code": code, "name": "Vazgeçen"}).encode(), ("127.0.0.1", CS_UDP)); s.close()
    time.sleep(5)
    check("vazgeçen telefon dinleyiciyi öldürmez", py._locate(peer) is not None)
    cs("approve 1")

    for junk in (b"\xff\xfe\x00", b"[]", b"{}", b'{"type":5}', b'{"type":"pair_request","code":{}}', b"x" * 60000):
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.sendto(junk, ("127.0.0.1", CS_UDP)); s.close()
        with socket.create_connection(("127.0.0.1", CS_TCP), 3) as t: t.sendall(junk + b"\n")
    check("bozuk paketlerden sonra çalışır", py.send_command(peer, {"cmd": "stop"})["ok"])
    check("yabancı anahtar reddedilir", py._locate(rc.PairedDevice("x", "x", "yabanci")), None)

    cs("refresh"); time.sleep(1.5)
    check("ağ değişince dinleyiciler yeniden kurulur", py.send_command(peer, {"cmd": "stop"})["ok"])

    saved = list(py.paired_devices); py.stop(); t0 = time.time()
    while time.time() - t0 < 60 and any(d["Online"] for d in cs("devices")): time.sleep(.5)
    check(f"kapanan telefon 'ulaşılamıyor' görünür ({time.time() - t0:.0f} sn)", any(d["Online"] for d in cs("devices")), False)
    py = start_py(saved); t0 = time.time()
    while time.time() - t0 < 75 and not all(d["Online"] for d in cs("devices")): time.sleep(.5)
    check(f"geri gelince kendiliğinden bağlanır ({time.time() - t0:.0f} sn)", all(d["Online"] for d in cs("devices")))

    before = len(cs("devices")); py.remove_paired_device(py.paired_devices[0].peer_id); time.sleep(1.5)
    check("telefon eşleştirmeyi kaldırınca burada da kalkar", len(cs("devices")), before - 1)
finally:
    p.stdin.close(); p.wait(5)
print("\nTÜM UYUM TESTLERİ GEÇTİ" if not failed else f"\n{failed} TEST BAŞARISIZ")
sys.exit(failed)
