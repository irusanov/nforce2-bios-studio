param([string]$Image='F:/[OC]/Mainboards/s.A/asus/a7n8x-e_deluxe/digitalbath/A7N8X-E_ED55_A6/A7N8X-E_ED55_A6.BIN')
$ErrorActionPreference='Stop'
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
$a=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes($Image))
$original=$a.SystemModule.GetData()
$api=[NF2BiosTool.Core.PostFrequency]
$patch=$api::Change($original,$true)
$a.ReplaceModule($a.SystemModule,$patch,$null)
$e=[NF2BiosTool.Core.AwardBios]::Load($a.Build($null))
$d=$e.SystemModule.GetData()
if($api::Detect($d) -ne 'Applied' -or ![Linq.Enumerable]::SequenceEqual($api::Change($d,$false),$original)){throw 'POST patch round trip'}
$cpu=[NF2BiosTool.Core.X86Cpu]::new()
$cpu.S[1]=0xf000
$cpu.S[2]=0x1000
$cpu.Load(0xf000,0,[byte[]]$d[0..65535])
foreach($fsb in 64..319){
    # ASUS adjusts 133/166 and treats a remainder of six specially.
    # Compare against its unmodified divider supplied with the full word.
    $cpu.Load(0xf000,0xabe8,[byte[]]$original[0xabe8..0xabf6])
    $cpu.Load(0xf000,0xff33,[BitConverter]::GetBytes([uint16]$fsb))
    $cpu.R[4]=0x1000
    $cpu.BX=4
    $cpu.AX=5
    $cpu.Ip=0xab53
    for($n=0;$n -lt 100 -and $cpu.Ip -ne 0xab87;$n++){$cpu.Step()}
    $reference=$cpu.AX
    $cpu.Load(0xf000,0xabe8,[byte[]]$d[0xabe8..0xabf6])
    foreach($divided in $false,$true){
        $cpu.Load(0xf000,0xff33,[byte[]]@(($fsb -band 255),0x92))
        $cpu.R[4]=0x1000
        $cpu.BX=4
        $cpu.AX=5
        $cpu.Ip=if($divided){0xab53}else{0xab4e}
        for($n=0;$n -lt 100 -and $cpu.Ip -ne 0xab87;$n++){$cpu.Step()}
        $expected=if($divided){$reference}else{$fsb}
        if($cpu.Ip -ne 0xab87 -or $cpu.SP -ne 0x1000 -or $cpu.AX -ne $expected){throw "FSB $fsb divided=$divided got $($cpu.AX) expected $expected"}
    }
}
$d[0xabe8]=0
if($api::Detect($d) -ne 'Unsupported'){throw 'Unknown reader accepted'}
'PASS POST reader, 512 synchronous and 4:5 cases'
