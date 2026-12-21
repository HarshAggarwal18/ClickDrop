"""Draws docs/assets/overview-{light,dark}.svg, the feature map shown in the README.

Run from the repository root:  python3 docs/assets/overview.py
Plain SVG (no scripts, no web fonts), so GitHub shows it as an image.
"""
import base64
import io
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
ICONS = ROOT / "android/app/src/main/kotlin/com/clickdrop/app/ui/Icons.kt"
MASCOT = ROOT / "windows/src/ClickDrop.App/Assets/Zippy/hero.png"
OUT = ROOT / "docs/assets"

FONT = "-apple-system, BlinkMacSystemFont, 'Segoe UI', Inter, Roboto, Helvetica, Arial, sans-serif"

icons = dict(re.findall(r'icon\("(\w+)", "([^"]+)"\)', ICONS.read_text()))

THEMES = {
    "light": dict(bg="#FFFFFF", page="#F5F5F7", card="#F5F5F7", text="#1D1D1F", sub="#6E6E73", line="#E5E5EA",
                  amber="#B86E00", chip="#FFF1D6", step="#FFFFFF"),
    "dark": dict(bg="#161618", page="#0D0D0F", card="#222225", text="#F5F5F7", sub="#A1A1A6", line="#2C2C2E",
                 amber="#FFB01F", chip="#3A2C10", step="#2A2A2D"),
}

# Category colours: (icon background, icon colour) per theme.
TONES = {
    "amber": {"light": ("#FFE7B3", "#9A5B00"), "dark": ("#4A3510", "#FFC24D")},
    "teal": {"light": ("#CFF3F8", "#04788A"), "dark": ("#0F3B42", "#4FD8EA")},
    "violet": {"light": ("#E9E3FF", "#5B3FC4"), "dark": ("#2E2650", "#B5A3FF")},
    "green": {"light": ("#D5F5E5", "#17804F"), "dark": ("#123826", "#5FD99B")},
    "rose": {"light": ("#FFE0E3", "#B4232E"), "dark": ("#47181C", "#FF8A92")},
    "slate": {"light": ("#E3E7EE", "#3A4658"), "dark": ("#2A303A", "#AEB9CB")},
}

STEPS = [
    ("1", "Pair once", "Scan the PC's QR code,", "match six digits"),
    ("2", "Send", "Ctrl+Shift+S on the PC,", "Share → ClickDrop on the phone"),
    ("3", "Verified", "Encrypted on your Wi-Fi,", "checked with SHA-256"),
    ("4", "Lands safely", "Nothing opens by itself,", "app installers refused"),
]

CARDS = [
    ("Up", "amber", "Send files", "Both ways", [
        "Ctrl+Shift+S in File Explorer",
        "Share → ClickDrop on the phone",
        "Drag and drop, whole folders",
        "Original quality, any size",
        "Progress, cancel, try again",
    ]),
    ("Clipboard", "teal", "Copy and paste", "Both ways", [
        "Copy on the PC: on the phone too",
        "Ctrl+Shift+V pastes from the phone",
        "Text, links, code and images",
        "Links pop up with Open",
        "Expires in 2 min, never stale",
    ]),
    ("Lock", "violet", "Browse files", "Off by default", [
        "Password, then Windows Hello",
        "or your fingerprint, to turn on",
        "Read-only, folders you choose",
        "Off when locked or time's up",
        "Every file opened is listed",
    ]),
    ("Shield", "green", "Security", "Always on", [
        "TLS 1.3, keys pinned at pairing",
        "Unknown devices refused",
        "Risky files held for Review",
        "Passwords never copied over",
        "No account, no cloud",
    ]),
    ("Retry", "rose", "Daily use", "Built in", [
        "Receive with phone in pocket",
        "History with search",
        "Check connection + hotspot tip",
        "Gaming mode and speed limit",
        "Clear steps when things fail",
    ]),
    ("Settings", "slate", "Your control", "Anytime", [
        "Change any shortcut",
        "Ctrl+Shift+X pauses everything",
        "Auto-receive per device",
        "Remove a device in one click",
        "Light and dark, PC and phone",
    ]),
]


def esc(s):
    return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


def mascot_data_uri():
    from PIL import Image
    im = Image.open(MASCOT).convert("RGBA")
    im.thumbnail((220, 220), Image.LANCZOS)
    buf = io.BytesIO()
    im.save(buf, "PNG", optimize=True)
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode()


def draw(theme):
    t = THEMES[theme]
    W = 1200
    pad = 40
    out = []
    a = out.append

    # Header
    a(f'<text x="{pad + 8}" y="96" font-size="40" font-weight="700" fill="{t["text"]}" letter-spacing="-0.8">ClickDrop at a glance</text>')
    a(f'<text x="{pad + 8}" y="134" font-size="19" fill="{t["sub"]}">Your Android phone and Windows PC, paired once. Files, copied text and links</text>')
    a(f'<text x="{pad + 8}" y="160" font-size="19" fill="{t["sub"]}">move between them on your own network. No account, no cloud, no internet.</text>')
    a(f'<image href="{MASCOT_URI}" x="{W - pad - 178}" y="34" width="150" height="150"/>')

    # How it works: four steps joined by a line
    y0 = 206
    a(f'<text x="{pad + 8}" y="{y0}" font-size="14" font-weight="700" fill="{t["amber"]}" letter-spacing="1.4">HOW IT WORKS</text>')
    sw = (W - 2 * pad - 3 * 16) / 4
    sy = y0 + 18
    sh = 96
    for i, (n, title, l1, l2) in enumerate(STEPS):
        x = pad + i * (sw + 16)
        a(f'<rect x="{x}" y="{sy}" width="{sw}" height="{sh}" rx="18" fill="{t["card"]}"/>')
        a(f'<circle cx="{x + 34}" cy="{sy + 34}" r="16" fill="#FFB01F"/>')
        a(f'<text x="{x + 34}" y="{sy + 40}" font-size="16" font-weight="700" fill="#1D1D1F" text-anchor="middle">{n}</text>')
        a(f'<text x="{x + 60}" y="{sy + 40}" font-size="18" font-weight="700" fill="{t["text"]}">{esc(title)}</text>')
        a(f'<text x="{x + 20}" y="{sy + 68}" font-size="14" fill="{t["sub"]}">{esc(l1)}</text>')
        a(f'<text x="{x + 20}" y="{sy + 87}" font-size="14" fill="{t["sub"]}">{esc(l2)}</text>')
        if i < 3:
            ax = x + sw + 8
            a(f'<path d="M{ax - 5},{sy + sh / 2 - 6} l6,6 l-6,6" fill="none" stroke="{t["sub"]}" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>')

    # Feature cards, 3 x 2
    gy = sy + sh + 44
    a(f'<text x="{pad + 8}" y="{gy}" font-size="14" font-weight="700" fill="{t["amber"]}" letter-spacing="1.4">WHAT IT DOES</text>')
    cw = (W - 2 * pad - 2 * 20) / 3
    ch = 262
    top = gy + 18
    for i, (icon, tone, title, chip, lines) in enumerate(CARDS):
        col, row = i % 3, i // 3
        x = pad + col * (cw + 20)
        y = top + row * (ch + 20)
        ibg, ink = TONES[tone][theme]
        a(f'<rect x="{x}" y="{y}" width="{cw}" height="{ch}" rx="22" fill="{t["card"]}"/>')
        a(f'<rect x="{x + 22}" y="{y + 22}" width="48" height="48" rx="14" fill="{ibg}"/>')
        a(f'<g transform="translate({x + 34},{y + 34})"><path d="{icons[icon.lower()]}" fill="{ink}"/></g>')
        a(f'<text x="{x + 84}" y="{y + 44}" font-size="21" font-weight="700" fill="{t["text"]}">{esc(title)}</text>')
        a(f'<text x="{x + 84}" y="{y + 66}" font-size="13" font-weight="600" fill="{ink}">{esc(chip)}</text>')
        for j, line in enumerate(lines):
            ly = y + 108 + j * 31
            a(f'<circle cx="{x + 30}" cy="{ly - 5}" r="3" fill="{ink}"/>')
            # Shortcuts in bold so they stand out
            m = re.match(r"^(Ctrl\+Alt\+\w)(.*)$", line)
            if m:
                a(f'<text x="{x + 44}" y="{ly}" font-size="16" fill="{t["text"]}"><tspan font-weight="700">{esc(m.group(1))}</tspan>{esc(m.group(2))}</text>')
            else:
                a(f'<text x="{x + 44}" y="{ly}" font-size="16" fill="{t["text"]}">{esc(line)}</text>')

    # Footer
    fy = top + 2 * ch + 20 + 46
    a(f'<line x1="{pad + 8}" y1="{fy - 26}" x2="{W - pad - 8}" y2="{fy - 26}" stroke="{t["line"]}" stroke-width="1.5"/>')
    a(f'<text x="{pad + 8}" y="{fy}" font-size="15" fill="{t["sub"]}"><tspan font-weight="700" fill="{t["text"]}">Coming next:</tspan>  resume after Wi-Fi drops · queue for an offline device · battery-friendly and instant modes</text>')
    H = fy + 40

    svg = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" font-family="{FONT}" '
           f'role="img" aria-label="ClickDrop features: send files, copy and paste, browse files, security, daily use and your control">'
           f'<rect x="1" y="1" width="{W - 2}" height="{H - 2}" rx="32" fill="{t["bg"]}" stroke="{t["line"]}" stroke-width="2"/>'
           + "".join(out) + "</svg>")
    (OUT / f"overview-{theme}.svg").write_text(svg)
    print(f"overview-{theme}.svg {len(svg) // 1024} KB, {W}x{H}")


MASCOT_URI = mascot_data_uri()
for th in THEMES:
    draw(th)
