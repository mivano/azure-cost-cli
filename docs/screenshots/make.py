#!/usr/bin/env python3
"""Makes the pictures for the README from the real tool with demo data.

Needs macOS or Linux, Python 3, the .NET SDK and Google Chrome (set CHROME to use another path).
Usage: docs/screenshots/make.py [name ...]     Without names, makes all pictures.

The demo data depends on the current date (UTC), so run this after the first week of a month, and make all
pictures on one day. Look at the result before you commit it: nothing here checks that the text fits.
"""
import datetime, fcntl, html, os, pathlib, pty, re, shlex, shutil, struct, subprocess, sys, tempfile, termios, unicodedata

HERE = pathlib.Path(__file__).resolve().parent
PROJECT = HERE.parent.parent / "src"
CHROME = os.environ.get("CHROME") or shutil.which("google-chrome") or \
    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
COLUMNS = 116

today = datetime.datetime.now(datetime.timezone.utc).date()
calendar = f"--from {today - datetime.timedelta(days=99)} --to {today}"

PICTURES = {
    "accumulated-cost": "accumulatedCost",
    "accumulated-cost-treemap": "accumulatedCost --chart treemap",
    "accumulated-cost-cumulative": "accumulatedCost --chart cumulative",
    "daily-costs": "dailyCosts --dimension ServiceName",
    "daily-costs-calendar": f"dailyCosts --chart calendar {calendar}",
    "daily-costs-heatmap": "dailyCosts --chart heatmap",
    "daily-costs-sparkline": "dailyCosts --chart sparkline",
    "cost-by-resource": "costByResource --exclude-meter-details --top 4",
    "cost-by-resource-treemap": "costByResource --chart treemap",
    "cost-by-resource-pareto": "costByResource --chart pareto",
    "cost-by-tag": 'costByTag --tag cost-center --filter "ResourceGroupName=rg-data-prod;rg-legacy-reports"',
    "detect-anomalies": "detectAnomalies",
    "detect-anomalies-sparkline": "detectAnomalies --chart sparkline",
    "budgets": "budgets",
    "budgets-gauge": "budgets --chart gauge",
    "diff": "diff",
    "diff-waterfall": "diff --chart waterfall",
    "diff-treemap": "diff --chart treemap",
    "threshold": "threshold service-spike --percentage 50",
}

ANSI = ["#000000", "#e5534b", "#57ab5a", "#c69026", "#539bf5", "#b083f0", "#39c5cf", "#c9d1d9",
        "#768390", "#ff6b63", "#6bc46d", "#daaa3f", "#6cb6ff", "#dcbdfb", "#56d4dd", "#ffffff"]
CSS = """body{margin:0;padding:16px;display:inline-block;background:transparent}
.window{background:#16181d;border-radius:10px;overflow:hidden;border:1px solid #3b3f46}
.bar{background:#2a2d34;color:#adbac7;font:13px/34px Menlo,Consolas,'DejaVu Sans Mono',monospace;padding:0 14px;white-space:pre}
.dot{display:inline-block;width:12px;height:12px;border-radius:6px;margin-right:8px;vertical-align:-1px}
pre{margin:0;padding:12px 16px 14px;color:#d5dbe2;font:14px/16px Menlo,Consolas,'DejaVu Sans Mono',monospace}
.wide{display:inline-block;width:2ch;height:16px;overflow:hidden;vertical-align:top;font-size:14px}"""


def run(arguments):
    """Runs the tool in a terminal, as it only uses colors there."""
    parent, child = pty.openpty()
    fcntl.ioctl(child, termios.TIOCSWINSZ, struct.pack("HHHH", 200, COLUMNS, 0, 0))
    env = {k: v for k, v in os.environ.items() if k not in ("CI", "NO_COLOR", "GITHUB_ACTIONS")}
    env |= {"TERM": "xterm-256color", "COLORTERM": "truecolor", "LC_ALL": "en_US.UTF-8", "AZURE_COST_CLI_CONFIG": "none"}
    process = subprocess.Popen(["dotnet", PROJECT / "bin/Debug/net10.0/azure-cost-cli.dll", *shlex.split(arguments), "--demo", "--quiet"],
                               stdin=child, stdout=child, stderr=child, env=env)
    os.close(child)
    output = b""
    while True:
        try:
            chunk = os.read(parent, 65536)
        except OSError:  # Linux reports the end of a terminal as an error
            break
        if not chunk:
            break
        output += chunk
    os.close(parent)
    if process.wait() != 0:
        sys.exit(f"{arguments} failed:\n{output.decode()}")
    return output.decode().replace("\r", "")


def to_html(text):
    """Converts the colors to HTML. Removes links and cursor movements."""
    text = re.sub(r"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[?0-9;]*[A-HJKSTfhl]|\x1b[=>]", "", text)
    style, parts = {}, []
    for part in re.split(r"(\x1b\[[0-9;]*m)", text.strip("\n")):
        codes = re.fullmatch(r"\x1b\[([0-9;]*)m", part)
        if codes:
            apply_codes([int(c or 0) for c in codes[1].split(";")], style)
        elif part:
            content = "".join(f'<span class="wide">{c}</span>' if unicodedata.east_asian_width(c) == "W" else html.escape(c)
                              for c in part if c != "\ufe0f")
            parts.append(f'<span style="{";".join(f"{k}:{v}" for k, v in style.items())}">{content}</span>')
    return "".join(parts)


def apply_codes(codes, style):
    while codes:
        code = codes.pop(0)
        if code == 0:
            style.clear()
        elif code == 1:
            style["font-weight"] = "bold"
        elif code == 2:
            style["opacity"] = ".65"
        elif code == 3:
            style["font-style"] = "italic"
        elif code == 4:
            style["text-decoration"] = "underline"
        elif code in (38, 48):
            if codes.pop(0) == 2:
                color = "rgb({},{},{})".format(*codes[:3])
                del codes[:3]
            else:
                color = palette(codes.pop(0))
            style["color" if code == 38 else "background"] = color
        elif 30 <= code < 38 or 90 <= code < 98:
            style["color"] = ANSI[code - 30 if code < 38 else code - 82]
        elif 40 <= code < 48 or 100 <= code < 108:
            style["background"] = ANSI[code - 40 if code < 48 else code - 92]
        else:
            sys.exit(f"Unknown color code {code}")


def palette(index):
    if index < 16:
        return ANSI[index]
    if index > 231:
        return "rgb({0},{0},{0})".format(8 + (index - 232) * 10)
    levels = [0, 95, 135, 175, 215, 255]
    index -= 16
    return f"rgb({levels[index // 36]},{levels[index // 6 % 6]},{levels[index % 6]})"


def make(name, arguments, folder):
    text = run(arguments)
    dots = "".join(f'<span class="dot" style="background:{c}"></span>' for c in ("#ff5f57", "#febc2e", "#28c840"))
    page = pathlib.Path(folder, "page.html")
    page.write_text(f'<!DOCTYPE html><meta charset="utf-8"><style>{CSS}pre{{width:{COLUMNS}ch}}</style><div class="window">'
                    f'<div class="bar">{dots}  $ azure-cost {html.escape(arguments)} --demo</div><pre>{to_html(text)}</pre></div>',
                    encoding="utf-8")
    lines = text.strip("\n").count("\n") + 1
    # Menlo at 14px is 8.43px wide.
    size = f"--window-size={int(COLUMNS * 8.43) + 68},{lines * 16 + 96}"
    subprocess.run([CHROME, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=2",
                    "--default-background-color=00000000", f"--user-data-dir={folder}/chrome", size,
                    f"--screenshot={HERE / name}.png", page.as_uri()], check=True, stderr=subprocess.DEVNULL)
    print(f"{name}.png", flush=True)


if __name__ == "__main__":
    unknown = set(sys.argv[1:]) - PICTURES.keys()
    if unknown:
        sys.exit(f"Unknown: {', '.join(unknown)}. Use one of: {', '.join(PICTURES)}")
    subprocess.run(["dotnet", "build", PROJECT / "azure-cost-cli.csproj", "--verbosity", "quiet", "-clp:ErrorsOnly"], check=True)
    folder = tempfile.mkdtemp()
    try:
        for name in sys.argv[1:] or PICTURES:
            make(name, PICTURES[name], folder)
    finally:
        shutil.rmtree(folder, ignore_errors=True)
