"""Regenerate native icons from the optical solid Treesi SVG.

Authoring-only requirement: CairoSVG. Not used during product builds.
"""

from pathlib import Path
import struct
import xml.etree.ElementTree as ET

import cairosvg


root = Path(__file__).resolve().parent.parent
brand = root / "assets" / "brand"
namespace = "{http://www.w3.org/2000/svg}"
ET.register_namespace("", namespace[1:-1])
native = ET.parse(brand / "treesi-symbol.svg").getroot()
native.attrib.update(viewBox="0 0 512 512", width="512", height="512")
native.find(namespace + "title").text = "Treesi high-contrast solid desktop icon"
shapes = [child for child in native if child.tag not in (namespace + "title", namespace + "defs")]
for shape in shapes:
    native.remove(shape)
native.append(ET.Element(namespace + "rect", {"width": "512", "height": "512", "rx": "108", "fill": "#101010"}))
group = ET.SubElement(native, namespace + "g", {"transform": "scale(2)"})
for shape in shapes:
    group.append(shape)
source = brand / "treesi-app-icon.svg"
source.write_text(ET.tostring(native, encoding="unicode"), encoding="utf-8", newline="\n")
sizes = (16, 20, 24, 32, 40, 48, 64, 128, 256, 512, 1024)
images = {}
for size in sizes:
    data = cairosvg.svg2png(url=str(source), output_width=size, output_height=size)
    images[size] = data
(brand / "treesi.png").write_bytes(images[256])
for size in (16, 20, 24, 32, 48, 64):
    (brand / f"treesi-icon-{size}.png").write_bytes(images[size])
symbol = (brand / "treesi-symbol.svg").read_text(encoding="utf-8")
for name, color in (("light", "#FFFFFF"), ("dark", "#17181C")):
    (brand / f"treesi-symbol-{name}.png").write_bytes(cairosvg.svg2png(
        bytestring=symbol.replace("#FFFFFF", color).encode(), output_width=64, output_height=64))
(brand / "treesi-brand.png").write_bytes(cairosvg.svg2png(url=str(brand / "treesi.svg"), output_width=512))
# Windows requires an ICO container; every size contains lossless PNG bytes.
members = [size for size in sizes if size <= 256]
offset = 6 + 16 * len(members)
entries = []
for size in members:
    entries.append(struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(images[size]), offset))
    offset += len(images[size])
(brand / "treesi.ico").write_bytes(struct.pack("<HHH", 0, 1, len(members)) + b"".join(entries) + b"".join(images[size] for size in members))
# Modern ICNS PNG members, including 16/32/64 logical sizes at 2x scale.
members = {b"icp4": 16, b"icp5": 32, b"icp6": 64, b"ic07": 128,
           b"ic08": 256, b"ic09": 512, b"ic10": 1024,
           b"ic11": 32, b"ic12": 64, b"ic13": 256, b"ic14": 512}
payload = b"".join(kind + struct.pack(">I", len(images[size]) + 8) + images[size]
                   for kind, size in members.items())
(brand / "treesi.icns").write_bytes(b"icns" + struct.pack(">I", len(payload) + 8) + payload)
