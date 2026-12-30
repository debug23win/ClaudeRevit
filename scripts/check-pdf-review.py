"""Smoke-test the packaged Windows renderer on a two-page PDF, without Revit."""
import json
from pathlib import Path
import subprocess
import tempfile

renderer = Path('ClaudeRevit/bin/Release/release/PdfReview/ClaudeRevit.PdfReview.exe').resolve(strict=True)
objects = [
    b'<< /Type /Catalog /Pages 2 0 R >>',
    b'<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>',
    b'<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 200 100] /Contents 5 0 R >>',
    b'<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 200 100] >>',
]
content = b'0 g 50 25 100 50 re f\n'
objects.append(b'<< /Length %d >>\nstream\n'%len(content) + content + b'endstream')
pdf = bytearray(b'%PDF-1.4\n')
xref = bytearray(b'xref\n0 6\n0000000000 65535 f \n')
for i, obj in enumerate(objects, 1):
    xref.extend(b'%010d 00000 n \n'%len(pdf))
    pdf.extend(b'%d 0 obj\n'%i + obj + b'\nendobj\n')
pdf.extend(xref + b'trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n'%len(pdf))
with tempfile.TemporaryDirectory() as folder:
    src = Path(folder)/'Листы 01.pdf'
    src.write_bytes(pdf)
    for page in (1,2):
        out = src.with_suffix(f'.{page}.png')
        metrics = json.loads(subprocess.check_output([renderer, src, str(page), out], timeout=45))
        assert metrics['pages']==2 and metrics['possible_blank']==(page==2), metrics
        assert len(metrics['ink_tiles_12x12']) == 144 and metrics['edge_mask']==0 and (sum(metrics['ink_tiles_12x12'])>0)==(page==1)
        assert out.read_bytes()[:8]==b'\x89PNG\r\n\x1a\n'
        print(metrics)
