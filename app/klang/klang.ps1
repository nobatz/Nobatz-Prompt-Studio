# Geraeusche und Musik: wertet arbeit/klang.f32 (16 kHz, mono) mit YAMNet aus. Nutzt nur, was in Windows eingebaut ist.
# Nur ASCII verwenden.
$ErrorActionPreference = 'Stop'
foreach ($n in 'LearningModel', 'LearningModelSession', 'LearningModelBinding', 'TensorFloat') {
  $null = [Type]::GetType("Windows.AI.MachineLearning.$n, Windows.AI.MachineLearning, ContentType=WindowsRuntime", $true)
}
$root = (Get-Location).Path
$model = [Windows.AI.MachineLearning.LearningModel]::LoadFromFilePath("$root\app\klang\yamnet.onnx")
$session = [Windows.AI.MachineLearning.LearningModelSession]::new($model)
foreach ($name in $env:H3_KLANG.Split(',')) {
  $b = [IO.File]::ReadAllBytes("$root\arbeit\$name.f32")
  $x = New-Object 'float[]' ($b.Length / 4)
  [Buffer]::BlockCopy($b, 0, $x, 0, $x.Length * 4)
  $bind = [Windows.AI.MachineLearning.LearningModelBinding]::new($session)
  $bind.Bind('waveform', [Windows.AI.MachineLearning.TensorFloat]::CreateFromArray([long[]]@($x.Length), $x))
  # Das Ergebnis landet in einem eigenen Tensor, weil PowerShell die Ergebnisliste nicht lesen kann.
  $out = [Windows.AI.MachineLearning.TensorFloat]::Create()
  $bind.Bind('output_0', $out)
  if (-not $session.Evaluate($bind, 'x').Succeeded) { throw 'Auswertung fehlgeschlagen' }
  $v = $out.GetAsVectorView()
  $y = [float[]]@($v)
  $o = New-Object 'byte[]' ($y.Length * 4)
  [Buffer]::BlockCopy($y, 0, $o, 0, $o.Length)
  [IO.File]::WriteAllBytes("$root\arbeit\$name.raw", $o)
}
