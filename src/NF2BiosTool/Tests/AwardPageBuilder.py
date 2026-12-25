"""Standalone offline builder. Start with the compiled AwardPageLab.exe path."""
import sys
import hashlib
import os
import tempfile
import tkinter as tk
import xml.etree.ElementTree as ET
from pathlib import Path
from tkinter import ttk, filedialog, messagebox, simpledialog
sys.path.insert(0,str(Path(__file__).resolve().parent))
from AwardPageLab import test


def save_new_image(path,image):
    if len(image)!=524288:
        raise ValueError("Expected a complete 512 KiB BIOS.")
    with open(path,"x+b") as output:
        if output.write(image)!=len(image):
            raise OSError("Incomplete write. Do not flash this file.")
        output.flush()
        os.fsync(output.fileno())
        output.seek(0)
        if output.read()!=image:
            raise OSError("Read-back verification failed. Do not flash this file.")
    return hashlib.sha256(image).hexdigest()


def new_item(name, labels, used):
    if not name.strip() or len(name)>41 or not name.isascii() or not name.isprintable():
        raise ValueError("Use a printable ASCII label up to 41 characters.")
    if not 2 <= len(labels) <= 256 or any(not s or len(s)>30 or not s.isascii()
                                         or not s.isprintable() for s in labels):
        raise ValueError("Use 2–256 printable options, each up to 30 characters.")
    width = (len(labels)-1).bit_length()
    for index in range(0x40,0x7a):
        for shift in range(9-width):
            mask = ((1<<width)-1)<<shift
            if any(int(i.get("cmos"),16)==index and int(i.get("mask"),16)&mask for i in used):
                continue
            item = ET.Element("Setting",label=name,cmos=f"{index:02X}",mask=f"{mask:02X}")
            for label in labels:
                ET.SubElement(item,"Option",label=label)
            return item
    raise ValueError("No provisional CMOS slot available.")


class Preview:
    def __init__(self,parent):
        self.parent = parent
        self.window = None

    def start(self,host,messages,fields):
        self.fields = fields
        self.window = w = tk.Toplevel(self.parent)
        w.title(f"Award Setup simulation   •   Host page {host}")
        w.grab_set()
        self.screen = tk.Text(w,width=80,height=25,font=("Consolas",13),
                              bg="#0000aa",fg="white",borderwidth=0,wrap="none")
        self.screen.pack()
        colors="000000 0000aa 00aa00 00aaaa aa0000 aa00aa aa5500 aaaaaa 555555 5555ff 55ff55 55ffff ff5555 ff55ff ffff55 ffffff".split()
        for attr in range(128):
            self.screen.tag_configure(f"vga{attr}",foreground="#"+colors[attr&15],background="#"+colors[attr>>4])
        ttk.Label(w,text="Keys as in Award: +/- or PgUp/PgDn change a value, Enter opens a list or number box, Esc goes back and keeps the values, F5 restores them.").pack()
        if messages:
            ttk.Label(w,text=messages,wraplength=730).pack()
        self.key = tk.IntVar(w)
        self.closed = False
        for key,code in dict(Up=0x4800,Down=0x5000,Left=0x4b00,Right=0x4d00,Prior=0x4900,Next=0x5100,
                             Home=0x4700,End=0x4f00,plus=0x4e2b,minus=0x4a2d,KP_Add=0x4e2b,KP_Subtract=0x4a2d,
                             Return=0x1c0d,F5=0x3f00,F10=0x4400,Escape=0x011b,BackSpace=0x0e08).items():
            w.bind("<"+key+">",lambda e,c=code:self.key.set(c))
        for digit in range(10):
            w.bind(str(digit),lambda e,d=digit:self.key.set(48+d))
        def close():
            self.closed = True
            self.key.set(0x011b)
        w.protocol("WM_DELETE_WINDOW",close)
        w.focus_set()

    def read_key(self,video):
        if self.closed:
            return 0x011b
        t = self.screen
        t.configure(state="normal")
        t.delete("1.0","end")
        for r in range(25):
            row = video[r*160:r*160+160]
            t.insert("end",row[::2].decode("cp437")+("\n" if r<24 else ""))
            start=0
            for end in range(1,81):
                if end==80 or row[2*end+1]!=row[2*start+1]:
                    t.tag_add(f"vga{row[2*start+1]&127}",f"{r+1}.{start}",f"{r+1}.{end}")
                    start=end
        t.configure(state="disabled")
        t.wait_variable(self.key)
        return self.key.get()

    def again(self,current,report):
        if self.closed:
            return False
        fields = sorted(set(f[0] for f in self.fields))
        summary = "  ".join(f"{i:02X}={current[i]:02X}" for i in fields)
        return messagebox.askyesno("Simulated Save & Exit",report+"\n\n"+summary+"\n\nReopen with these values? "
                                   "Closing discards the session.",parent=self.window)


class Builder:
    def __init__(self,w,tool):
        self.root,self.tool = w,tool
        w.title("Award extension lab   •   Offline")
        w.configure(padx=16,pady=14)
        self.title = tk.StringVar(value="Advanced Tweaks")
        self.bios = tk.StringVar()
        self.host = tk.StringVar(value="auto")
        self.doc = ET.Element("NF2Tweaks",version="2")
        def button(parent,label,fn):
            def run():
                try:
                    fn()
                except Exception as e:
                    messagebox.showerror("Extension lab",str(e),parent=w)
            ttk.Button(parent,text=label,command=run).pack(side="left",padx=3)
        bar = ttk.Frame(w)
        bar.pack(fill="x")
        button(bar,"Open BIOS",self.choose)
        ttk.Entry(bar,width=55,textvariable=self.bios,state="readonly").pack(side="left")
        ttk.Label(bar,text="  Host page ").pack(side="left")
        ttk.Entry(bar,width=5,textvariable=self.host).pack(side="left")
        ttk.Label(w,text="Set name").pack(anchor="w",pady=(12,2))
        ttk.Entry(w,textvariable=self.title).pack(fill="x")
        self.rows = tk.Listbox(w,height=17,font=("Consolas",11),exportselection=False)
        self.rows.pack(fill="both",expand=True,pady=8)
        actions = ttk.Frame(w)
        actions.pack(fill="x")
        for text,fn in [("Import set",self.load),("Add setting",self.add),("Remove",self.remove),
                        ("Export set",self.save),("Test Save & Exit",self.preview),
                        ("Save BIOS As...",self.export_image)]:
            button(actions,text,fn)
        self.status = tk.StringVar(value="Experimental • Save BIOS As creates a new file. No hardware is flashed.")
        ttk.Label(w,textvariable=self.status).pack(pady=8)

    def choose(self):
        path = filedialog.askopenfilename()
        if path:
            self.bios.set(path)

    def refresh(self):
        self.rows.delete(0,"end")
        for i in self.doc.findall("Setting"):
            self.rows.insert("end",f"  {i.get('cmos')}/{i.get('mask')}   {i.get('label')}")

    def load(self):
        path = filedialog.askopenfilename(filetypes=[("Setup Tweaks","*.nf2tweaks *.nf7tweaks"),("XML","*.xml")])
        if path:
            doc = ET.parse(path).getroot()
            if doc.tag not in ("NF2Tweaks","NF7Tweaks") or doc.get("version")!="2":
                raise ValueError("Expected a version 2 Setup Tweaks set.")
            if self.rows.size() and not messagebox.askyesno("Import","Replace current settings?"):
                return
            doc.tag = "NF2Tweaks"
            self.doc = doc
            self.title.set(doc.get("name","Advanced Tweaks"))
            self.refresh()

    def add(self):
        if self.rows.size()>=255:
            raise ValueError("Maximum 255 settings per extension.")
        name = simpledialog.askstring("Setting","Label")
        if not name:
            return
        text = simpledialog.askstring("Options","Separate options with | in stored value order",
                                      initialvalue="Auto | Disabled | Enabled")
        if text:
            self.doc.append(new_item(name,[s.strip() for s in text.split("|")],self.doc.findall("Setting")))
            self.refresh()

    def remove(self):
        if self.rows.curselection():
            self.doc.remove(self.doc.findall("Setting")[self.rows.curselection()[0]])
            self.refresh()

    def write(self,path):
        self.doc.set("name",self.title.get())
        ET.ElementTree(self.doc).write(path,encoding="utf-8",xml_declaration=True)

    def save(self):
        path = filedialog.asksaveasfilename(defaultextension=".nf2tweaks",
                                             filetypes=[("Setup Tweaks","*.nf2tweaks")])
        if path:
            if Path(path).suffix.lower()!=".nf2tweaks" or Path(path).resolve()==Path(self.bios.get()).resolve():
                raise ValueError("Choose a separate .nf2tweaks file.")
            self.write(path)

    def export_image(self):
        if not self.bios.get() or not self.rows.size():
            raise ValueError("Open a BIOS and import or add settings first.")
        self.status.set("Checking Setup, CMOS save, register writes and boot hooks…")
        self.root.update_idletasks()
        try:
            with tempfile.TemporaryDirectory() as folder:
                page = Path(folder)/"page.nf2tweaks"
                self.write(page)
                image,replaces,report,host = test(self.tool,str(page),self.bios.get(),self.host.get())
        finally:
            self.status.set("Experimental • Save BIOS As creates a new file. No hardware is flashed.")
        if replaces and not messagebox.askyesno("Replace existing ISA ROM?",
                report+"\n\nReplace that ROM in the exported BIOS?",default="no",icon="warning",parent=self.root):
            return
        if not messagebox.askyesno("Experimental BIOS export",
                f"{self.title.get()} on page {host}\n{report}\n\n"
                "Hardware boot is unverified. The board may fail to POST. Keep the original BIOS and a recovery method ready.\n\n"
                "This saves the controls and their actions. Preview selections are not flashed. Existing CMOS bits may activate settings on the first boot. "
                "Keep the original image for recovery.\n\nSave a new BIOS file?",
                default="no",icon="warning",parent=self.root):
            return
        path = filedialog.asksaveasfilename(parent=self.root,title="Save experimental BIOS to a new file",
            defaultextension=".bin",initialfile=Path(self.bios.get()).stem+"-extension.bin",
            filetypes=[("BIOS","*.bin"),("All files","*.*")])
        if not path:
            return
        try:
            digest = save_new_image(path,image)
        except FileExistsError:
            raise ValueError("That file already exists. Choose a new filename.")
        messagebox.showinfo("BIOS saved",f"{path}\n\n512 KiB verified by read-back\nSHA-256\n{digest}",parent=self.root)

    def preview(self):
        if not self.bios.get() or not self.rows.size():
            raise ValueError("Open a BIOS and import or add settings first.")
        with tempfile.TemporaryDirectory() as folder:
            page = Path(folder)/"page.nf2tweaks"
            self.write(page)
            live = Preview(self.root)
            try:
                test(self.tool,str(page),self.bios.get(),self.host.get(),live)
            finally:
                if live.window:
                    live.window.destroy()


def main():
    with tempfile.TemporaryDirectory() as work:
        root = tk.Tk()
        builder = Builder(root,sys.argv[1])
        if sys.argv[2:3] == ["--snapshot"]:
            snapshot = Path(work)/"Setup snapshot.bin"
            snapshot.write_bytes(sys.stdin.buffer.read())
            builder.bios.set(str(snapshot))
            builder.host.set(sys.argv[3])
            root.title("Setup extension   •   Current image snapshot   •   Experimental")
        root.mainloop()


if __name__=="__main__":
    main()
