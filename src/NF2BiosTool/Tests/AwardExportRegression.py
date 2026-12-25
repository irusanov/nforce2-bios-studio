"""Run with the packaged helper path and one or more original BIOS paths."""
from pathlib import Path
import subprocess
import sys
import tempfile
from unittest.mock import patch

tool = Path(sys.argv[1]).resolve()
sys.path.insert(0, str(tool.parent))
import AwardPageBuilder as gui

page = Path(__file__).resolve().with_name("MemoryCommandRate.nf2tweaks")
root = gui.tk.Tk()
root.withdraw()
builder = gui.Builder(root, str(tool))
builder.doc = gui.ET.parse(page).getroot()
builder.title.set(builder.doc.get("name"))
builder.refresh()
builder.host.set("auto")
for source in map(Path, sys.argv[2:]):
    original = source.read_bytes()
    builder.bios.set(str(source))
    with tempfile.TemporaryDirectory() as folder:
        output = Path(folder) / "export.bin"
        with patch.object(gui.filedialog,"asksaveasfilename",return_value=str(output)), \
             patch.object(gui.messagebox,"askyesno",return_value=True) as questions, \
             patch.object(gui.messagebox,"showinfo"):
            builder.export_image()
        assert source.read_bytes() == original
        image = output.read_bytes()
        assert len(image) == 524288 and image != original
        assert questions.call_count == (2 if b"A7N8X-E_ISA" in original else 1)
        try:
            gui.save_new_image(output, original)
            raise AssertionError("Overwrite allowed")
        except FileExistsError:
            assert output.read_bytes() == image
        result = subprocess.run([tool, output, page, "auto"], input=b"", capture_output=True)
        assert result.returncode and b"Missing renderer" in result.stderr, result.stderr
        print("PASS", source)
root.destroy()
