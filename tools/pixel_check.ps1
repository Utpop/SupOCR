Add-Type -AssemblyName System.Drawing
$bmp = [System.Drawing.Bitmap]::FromFile("C:\Users\LocalAcc\Documents\SUPTOSRT\tools\window3.png")
$nonWhite = 0
$total = 0
for ($y = 100; $y -lt $bmp.Height; $y += 20) {
  for ($x = 0; $x -lt $bmp.Width; $x += 20) {
    $c = $bmp.GetPixel($x, $y)
    $total++
    if ($c.R -lt 240 -or $c.G -lt 240 -or $c.B -lt 240) { $nonWhite++ }
  }
}
Write-Output ("sampled=$total nonWhite=$nonWhite")
$bmp.Dispose()