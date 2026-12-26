import re, sys, io, uuid, json, html as _html, urllib.request, urllib.parse, http.cookiejar

BASE = "http://localhost:5080"
results = []

class Client:
    def __init__(self):
        self.cj = http.cookiejar.CookieJar()
        class NoRedirect(urllib.request.HTTPRedirectHandler):
            def redirect_request(self, *a, **k): return None
        self.op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cj), NoRedirect)
        self.follow = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cj))

    def req(self, method, path, data=None, headers=None, follow=True, raw=False):
        h = headers or {}
        body = None
        if data is not None:
            if isinstance(data, (bytes, bytearray)): body = data
            elif isinstance(data, dict):
                body = urllib.parse.urlencode(data).encode(); h.setdefault("Content-Type", "application/x-www-form-urlencoded")
            else: body = data.encode()
        r = urllib.request.Request(BASE + path, data=body, headers=h, method=method)
        op = self.follow if follow else self.op
        try:
            resp = op.open(r)
            return resp.status, resp.read() if raw else _html.unescape(resp.read().decode("utf-8", "replace")), resp.geturl(), resp.headers
        except urllib.error.HTTPError as e:
            return e.code, (e.read() if raw else _html.unescape(e.read().decode("utf-8", "replace"))), path, e.headers

    def token(self, html):
        m = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', html)
        return m.group(1) if m else None

    def get(self, path, **k): return self.req("GET", path, **k)

    def post(self, path, data, page=None, **k):
        page = page or path.split("?")[0]
        st, html, _, _ = self.get(page)
        d = dict(data); d["__RequestVerificationToken"] = self.token(html)
        return self.req("POST", path, d, **k)

    def multipart(self, path, fields, files, page=None):
        page = page or path.split("?")[0]
        st, html, _, _ = self.get(page)
        b = "----x" + uuid.uuid4().hex
        out = io.BytesIO()
        fields = dict(fields); fields["__RequestVerificationToken"] = self.token(html)
        for k, v in fields.items():
            out.write(f'--{b}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n'.encode())
        for name, (fn, content, ctype) in files.items():
            out.write(f'--{b}\r\nContent-Disposition: form-data; name="{name}"; filename="{fn}"\r\nContent-Type: {ctype}\r\n\r\n'.encode())
            out.write(content); out.write(b"\r\n")
        out.write(f"--{b}--\r\n".encode())
        return self.req("POST", path, out.getvalue(), {"Content-Type": f"multipart/form-data; boundary={b}"})

def check(name, cond, detail=""):
    results.append((name, bool(cond), detail))
    print(("PASS " if cond else "FAIL ") + name + (("  -> " + str(detail)[:200]) if (detail and not cond) else ""))

def login(c, email, pw):
    return c.post("/Account/Login", {"Email": email, "Password": pw})

def strip(html):
    return re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " ", html))

demo_pw = sys.argv[1]
a = Client()
st, html, url, _ = login(a, "ahmet@example.com", demo_pw)
check("Giriş (demo hesap)", "Merhaba, Ahmet" in html, url)

# KT-05 / FR-BIL-04,05,07
st, html, _, _ = a.get("/Knowledge?q=" + urllib.parse.quote("Geçen yaz gittiğim otelin adı neydi?"))
t = strip(html)
check("FR-BIL-05 yanıt: Mavi Zeytin Butik Otel", "Mavi Zeytin Butik Otel" in t, t[t.find("Arşivden yanıt"):][:300])
check("FR-BIL-05 yanıt: 18–23 Temmuz 2026, Datça", "18–23 Temmuz 2026" in t and "Datça" in t)
check("FR-BIL-05 dayanak: rezervasyon belgesi", "Datça rezervasyon onayı.pdf" in t and "sayfa 1" in t)
check("FR-BIL-04 başka yıllar dışarıda (Beypazarı yanıtta yok)", "Beypazarı" not in t[t.find("Arşivden yanıt"):t.find("Koleksiyonlar")])
m = re.search(r'/Knowledge/Preview\?item=(\d+)&file=(\d+)&page=(\d+)', html)
check("Kaynak bağlantısı var", m is not None)
if m:
    st, h2, _, _ = a.get(f"/Knowledge/Preview?item={m.group(1)}&file={m.group(2)}&page=1")
    check("FR-BIL-07 kaynak önizleme otel adını gösterir", "Mavi Zeytin Butik Otel" in h2 and "PDF belgesi" in h2)
    file_id = m.group(2)
    st, pdf, _, hd = a.get(f"/files/knowledge/{file_id}", raw=True)
    check("PDF indirilebilir (sahip)", st == 200 and pdf[:4] == b"%PDF")

st, html, _, _ = a.get("/Knowledge?q=" + urllib.parse.quote("2025’teki kamu verisi sunumum nerede?"))
t = strip(html)
check("Sunum sorusu: Ankara Kongre Merkezi", "Ankara Kongre Merkezi" in t[t.find("Arşivden yanıt"):][:400] if "Arşivden yanıt" in t else False)

st, html, _, _ = a.get("/Knowledge?q=" + urllib.parse.quote("Geçen yaz tatilde yediğim balık restoranı neydi?"))
t = strip(html)
check("FR-BIL-06 eşleşme yoksa belirtir", "Kayıt bulunamadı" in t or "bulunamadı" in t, t[t.find("Sonuç"):][:200])

# İkinci geçerli tatil -> seçenekler
st, html, _, _ = a.multipart("/Knowledge?handler=Save", {"kind": "Activity", "title": "Kaş aile tatili", "summary": "Yaz tatili otel", "start": "2026-08-10", "end": "2026-08-15", "place": "Kaş, Antalya", "collection": "Seyahatler", "body": "Otel: Mavi Deniz Otel"}, {})
st, html, _, _ = a.get("/Knowledge?q=" + urllib.parse.quote("Geçen yaz gittiğim otelin adı neydi?"))
t = strip(html)
check("FR-BIL-06 iki geçerli tatil: seçenek sunar, tek otel kesin değil", "Hangisini kastettiniz" in t and "Datça" in t and "Kaş" in t and "Arşivden yanıt" not in t, t[t.find("Birden"):][:300])
# sil -> tek yanıta döner
st, h, _, _ = a.get("/Knowledge")
kas_id = re.search(r'/Knowledge\?item=(\d+)#detay"[^>]*>.*?Kaş aile tatili', h, re.S)
mm = re.findall(r'href="/Knowledge\?item=(\d+)#detay"><span class="ico">[^<]*</span><span class="grow"><b>([^<]*)</b>', h)
kas = [i for i, n in mm if n == "Kaş aile tatili"]
if kas:
    a.post("/Knowledge?handler=Delete", {"id": kas[0]}, page="/Knowledge?item=" + kas[0])
    st, html, _, _ = a.get("/Knowledge?q=" + urllib.parse.quote("Geçen yaz gittiğim otelin adı neydi?"))
    check("Silinen kayıt aramadan çıkar (BIL-01/NFR-GIZ-02)", "Mavi Zeytin Butik Otel" in strip(html) and "Mavi Deniz" not in strip(html))

# FR-TAK-03
st, html, _, _ = a.post("/Calendar?handler=Command", {"Command": "Cuma 14.00’te toplantı"}, page="/Calendar")
inp = re.findall(r'name="Form.(Title|Start)" value="([^"]*)"', html)
d = dict(inp)
check("FR-TAK-03 Cuma 14.00'te toplantı -> 2026-11-27T14:00", d.get("Start") == "2026-11-27T14:00" and d.get("Title") == "Toplantı", d)

# FR-TAK-04 çakışma + alternatif (Cuma 15.00 Birim toplantısı 15-16)
st, html, _, _ = a.post("/Calendar?handler=Command", {"Command": "Cuma 15.00’te prova 30 dakika"}, page="/Calendar")
t = strip(html)
check("FR-TAK-04 çakışma uyarısı ve 16.00 alternatifi", "Birim toplantısı" in t and "16.00–16.30" in t, t[t.find("Çakışma"):][:250])
st, html, _, _ = a.post("/Calendar?handler=Command", {"Command": "Cuma 16.00’da prova"}, page="/Calendar")
check("16.00'da başlayan etkinlik 16.00'da bitenle çakışmaz (Birim toplantısı 15-16)", "Çakışma:" not in strip(html))

# FR-TAK-01 doğrulama
st, html, _, _ = a.post("/Calendar?handler=Save", {"Form.Title": "Hatalı", "Form.Start": "2026-11-27T17:00", "Form.End": "2026-11-27T16:00", "Form.Category": "İş", "Form.ReminderMinutes": "30"}, page="/Calendar")
check("FR-TAK-01 başlangıçtan önce biten kayıt kaydedilemez", "Bitiş zamanı başlangıçtan sonra olmalı" in html)

# FR-TAK-05: etkinliği taşı, hatırlatma 15.30'a taşınsın
st, html, _, _ = a.post("/Calendar?handler=Save", {"Form.Title": "Prova", "Form.Start": "2026-11-30T15:00", "Form.End": "2026-11-30T16:00", "Form.Category": "İş", "Form.ReminderMinutes": "30"}, page="/Calendar")
st, html, _, _ = a.get("/Calendar?start=2026-11-30")
pid = re.search(r'/Calendar\?open=(\d+)&start=[^"]*"[^>]*title="Prova"', html)
check("Etkinlik oluştu", pid is not None)
if pid:
    eid = pid.group(1)
    a.post("/Calendar?handler=Save", {"Form.Id": eid, "Form.Title": "Prova", "Form.Start": "2026-11-30T16:00", "Form.End": "2026-11-30T17:00", "Form.Category": "İş", "Form.ReminderMinutes": "30"}, page="/Calendar")
    # bildirim: 30 Kasım 15:30 olduğunda; saat sabit 23 Kasım -> doğrudan DB kontrolü yapılamaz, silme sonrası iptal kontrolü
    a.post("/Calendar?handler=Delete", {"id": eid}, page="/Calendar")
    st, html, _, _ = a.get("/Calendar?start=2026-11-30")
    check("FR-TAK-01 silinen etkinlik takvimde yok", 'title="Prova"' not in html)

# FR-TAK-06 arşive kaydet: kopya yok
st, html, _, _ = a.get("/Calendar")
ev = re.search(r'/Calendar\?open=(\d+)&start=[^"]*"[^>]*title="Bütçe oturumu"', html)
if ev:
    st, h1, _, _ = a.post("/Calendar?handler=Archive", {"id": ev.group(1), "note": "Bütçe kararları alındı"}, page="/Calendar?open=" + ev.group(1))
    st, h2, _, _ = a.post("/Calendar?handler=Archive", {"id": ev.group(1), "note": ""}, page="/Calendar?open=" + ev.group(1))
    st, k, _, _ = a.get("/Knowledge")
    check("FR-TAK-06 ikinci kez bağlamada kopya oluşmaz", k.count("Bütçe oturumu") == 1 and "zaten arşivde" in strip(h2), k.count("Bütçe oturumu"))

# KT-03 ekstre
st, html, url, _ = a.post("/Finance?handler=Sample", {}, page="/Finance")
t = strip(html)
check("FR-FIN-01 önizleme: hatalı satır no ve neden", "Geçersiz tarih" in t and "hatalı satır" in t, t[t.find("İçe aktarma"):][:250])
tok = re.search(r'name="token" value="([a-f0-9]+)"', html)
before = strip(a.get("/Finance")[1])
st, html, _, _ = a.post("/Finance?handler=Confirm", {"token": tok.group(1)}, page="/Finance?preview=" + tok.group(1))
t = strip(html)
check("Ekstre aktarıldı", "işlem aktarıldı" in t, t[:400])
# aynı dosyayı tekrar yükle
st, html, url, _ = a.post("/Finance?handler=Sample", {}, page="/Finance")
tok2 = re.search(r'name="token" value="([a-f0-9]+)"', html)
st, html, _, _ = a.post("/Finance?handler=Confirm", {"token": tok2.group(1)}, page="/Finance?preview=" + tok2.group(1))
check("FR-FIN-02 aynı dosya ikinci kez: kayıt artmaz", "daha önce aktarılmış" in strip(html), strip(html)[:300])

# Üyelik önerisi onaylanana kadar aktif sayısı artmaz
st, html, _, _ = a.get("/Finance")
t = strip(html)
check("FR-FIN-05 öneri üretildi, aktif sayısı hâlâ 5", "Tekrarlayan ödeme" in t and re.search(r"Aktif üyelikler\s*5", t) is not None, t[t.find("Aktif"):][:80])

# NFR-GUV-02
st, html, _, _ = a.multipart("/Finance?handler=Upload", {}, {"file": ("ekstre.pdf", b"MZ\x90\x00" + b"\x00" * 200, "application/pdf")}, page="/Finance")
check("NFR-GUV-02 uzantısı değiştirilmiş çalıştırılabilir reddedilir", "içeriği" in strip(html) and "uyuşmuyor" in strip(html) or "çalıştırılabilir" in strip(html), strip(html)[:300])
big = b"%PDF-1.4\n" + b"0" * (21 * 1024 * 1024)
st, html, _, _ = a.multipart("/Finance?handler=Upload", {}, {"file": ("buyuk.pdf", big, "application/pdf")}, page="/Finance")
check("NFR-GUV-02 21 MB belge reddedilir", st in (400, 413) or "20 MB" in strip(html), (st, strip(html)[:120]))

# KT-01 CV -> site
st, html, _, _ = a.post("/Site?handler=SampleCv", {}, page="/Site")
t = strip(html)
check("FR-WEB-01 örnek CV'den alanlar taslakta", "Strateji ve Planlama Uzmanı" in t and "ahmet.ozdemir@example.com" in html, t[:200])
# CV'de olmayan alan boş: adres
check("FR-WEB-01 CV'de bulunmayan alan (ev adresi) boş", re.search(r'name="homeAddress" value=""', html) is not None)
slug = re.search(r'/p/([a-z0-9-]+)/cv|href="/p/([a-z0-9-]+)"', html)
anon = Client()
st, h, _, _ = anon.get("/p/ahmet-ozdemir")
check("FR-WEB-04 onay öncesi taslak ziyaretçiye kapalı", st == 404, st)
# unvan değiştir
a.post("/Site?handler=SaveProfile", {"fullName": "Ahmet Özdemir", "title": "Kıdemli Strateji Uzmanı", "bio": "Kısa biyografi", "education": "Lisans", "experience": "Uzman", "skills": "Planlama, Analiz", "email": "ahmet@example.com", "phone": "0532 111 22 33", "homeAddress": "Gizli Mah. No:1", "contactOpen": "true"}, page="/Site")
st, h, _, _ = anon.get("/p/ahmet-ozdemir")
check("FR-WEB-02 kaydedilen taslak yayımlanmadan ziyaretçiye görünmez", st == 404)
key = re.search(r'name="key" value="([a-f0-9]+)"', a.get("/Site")[1]).group(1)
st, html, _, _ = a.post("/Site?handler=Publish", {"key": key, "confirm": "true"}, page="/Site")
check("Yayım", "yayımlandı" in strip(html), strip(html)[:200])
st, html, _, _ = a.post("/Site?handler=Publish", {"key": key, "confirm": "true"}, page="/Site")
v = re.findall(r"Sürüm (\d+)", strip(a.get("/Site")[1]))
check("NFR-BUT-01 aynı istek tekrarında sürüm çoğalmaz", len(set(v)) == 1, v)
st, h, _, _ = anon.get("/p/ahmet-ozdemir")
check("FR-WEB-05 onaydan sonra ziyaretçi son onaylı unvanı görür", st == 200 and "Kıdemli Strateji Uzmanı" in h)
check("FR-WEB-05 özel telefon/adres sitede yok", "0532 111 22 33" not in h and "Gizli Mah" not in h)
st, docx, _, hd = anon.get("/p/ahmet-ozdemir/cv", raw=True)
import zipfile
z = zipfile.ZipFile(io.BytesIO(docx)); xml = z.read("word/document.xml").decode("utf-8")
check("FR-WEB-05 yayıma özel CV indirilir; telefon/adres yok", st == 200 and "Ahmet" in xml and "0532 111 22 33" not in xml and "Gizli Mah" not in xml)
# taslak değişir ama yayın değişmez (ziyaretçi son onaylanan)
a.post("/Site?handler=SaveProfile", {"fullName": "Ahmet Özdemir", "title": "TASLAK UNVAN", "bio": "x", "contactOpen": "true"}, page="/Site")
st, h, _, _ = anon.get("/p/ahmet-ozdemir")
check("FR-WEB-02 ziyaretçi görünümünde son onaylanan unvan kalır", "Kıdemli Strateji Uzmanı" in h and "TASLAK UNVAN" not in h)
# FR-WEB-07: ikinci yayın, sonra ilk sürümü yeniden yayımla
key2 = re.search(r'name="key" value="([a-f0-9]+)"', a.get("/Site")[1]).group(1)
a.post("/Site?handler=Publish", {"key": key2, "confirm": "true"}, page="/Site")
st, h, _, _ = anon.get("/p/ahmet-ozdemir"); check("2. yayın: yeni unvan", "TASLAK UNVAN" in h)
vers = a.get("/Site")[1]
v1 = re.findall(r'href="/Site\?v=(\d+)#yayin"', vers)
first = sorted(map(int, v1))[0]
a.post("/Site?handler=Republish", {"versionId": str(first), "confirm": "true"}, page=f"/Site?v={first}")
st, h, _, _ = anon.get("/p/ahmet-ozdemir")
check("FR-WEB-07 ilk sürüm yeniden yayımlanınca ziyaretçi ilk içeriği görür", "Kıdemli Strateji Uzmanı" in h and "TASLAK UNVAN" not in h)
# FR-WEB-06
a.post("/Site?handler=Unpublish", {}, page="/Site")
st, h, _, _ = anon.get("/p/ahmet-ozdemir"); st2, _, _, _ = anon.get("/p/ahmet-ozdemir/cv", raw=True)
check("FR-WEB-06 yayından kaldırma: site ve CV bağlantısı kapanır", st == 404 and st2 == 404, (st, st2))

# KT-02 paylaşılabilir -> öneri
st, html, _, _ = a.get("/Site")
check("FR-WEB-03 Kamu Verisi Çalıştayı önerisi: başlık, metin, bağlantı", "Kamu Verisi Çalıştayı" in html and "example.org/etkinlik/kamu-verisi-calistayi" in html and "Kaynak kayıt" in strip(html))

# KT-04 / FR-SOS
st, html, _, _ = a.get("/Social?plan=2")
t = strip(html)
check("FR-SOS-05 yıldönümünde dolu aralık elenir (19.00 dolu)", "Buluşma planı" in t and "19.00–21.00" not in t and "Evlilik yıldönümü" in t, t[t.find("Buluşma planı"):][:300])
st, html, _, _ = a.get("/Social")
t = strip(html)
check("FR-SOS-03 30 günlük liste", "Deniz’in okul gösterisi" in t and "Annemin doğum günü" in t)

# KT-06 çapraz erişim
b = Client()
st, html, _, _ = b.post("/Account/Register", {"DisplayName": "Test İki", "Email": f"iki{uuid.uuid4().hex[:6]}@example.com", "Password": "Parola12345"})
check("İkinci hesap oluştu", "Merhaba, Test" in html, strip(html)[:150])
st, _, _, _ = b.get(f"/files/knowledge/{file_id}", raw=True)
check("NFR-GUV-01 başka hesap özel belgeyi indiremez", st == 404, st)
st, html, _, _ = b.get(f"/Knowledge/Preview?item={m.group(1)}&file={file_id}&page=1")
check("NFR-GUV-01 başka hesap önizleme açamaz", "erişilemiyor" in html and "Mavi Zeytin" not in html)
st, html, _, _ = b.get("/Knowledge?q=" + urllib.parse.quote("Geçen yaz gittiğim otelin adı neydi?"))
check("NFR-GUV-01 başka hesap aramada veri görmez", "Mavi Zeytin" not in html and "bulunamadı" in strip(html))
st, _, url, _ = anon.get(f"/files/knowledge/{file_id}", follow=False, raw=True)
check("NFR-GUV-01 oturumsuz erişim reddedilir", st in (401, 302), st)
st, _, _, _ = anon.get("/Knowledge", follow=False)
check("Oturumsuz özel sayfa girişe yönlendirir", st == 302)
st, _, _, _ = b.get("/Calendar?open=1")
st, html, _, _ = b.get("/Calendar?open=1")
check("NFR-GUV-01 başka hesabın etkinliği açılmaz", "Hafta açılışı" not in html)
# boş arşiv
st, html, _, _ = b.get("/Knowledge?q=" + urllib.parse.quote("otel"))
check("FR-BIL-06 boş arşivde kayıt bulunamadı", "bulunamadı" in strip(html))

# Asistan API
st, js, _, _ = a.req("POST", "/api/assistant", json.dumps({"question": "Cuma 14.00’te toplantı"}), {"Content-Type": "application/json", "RequestVerificationToken": a.token(a.get("/")[1])})
check("Asistana sor: takvim komutu", st == 200 and "27.11.2026" in js, js[:200])

fails = [r for r in results if not r[1]]
print(f"\n{len(results) - len(fails)}/{len(results)} geçti")
sys.exit(1 if fails else 0)
