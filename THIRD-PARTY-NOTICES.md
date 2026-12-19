# Third-Party Notices

## FFmpeg 7.1.1 (essentials build, GyanD / codexffmpeg)

- Bundled binary: `ffmpeg.exe`, placed beside `StreamerHost.exe` in the package.
- Source: https://github.com/GyanD/codexffmpeg/releases/tag/7.1.1
  (pinned asset `ffmpeg-7.1.1-essentials_build.zip`,
  SHA256 `04861D3339C5EBE38B56C19A15CF2C0CC97F5DE4FA8910E4D47E5E6404E4A2D4`,
  fetched and verified by `scripts/Get-BundledFfmpeg.ps1`).
- License: GNU General Public License v3 (`--enable-gpl --enable-version3`).
  The full license text ships in the package as
  `StreamerHost\LICENSE-ffmpeg.txt`.
- Source code: https://ffmpeg.org/download.html and
  https://github.com/FFmpeg/FFmpeg (tag `n7.1.1`).
- FFmpeg is a trademark of Fabrice Bellard. This project is not affiliated
  with or endorsed by the FFmpeg project.
- Libraries linked into this build include libx264 (GPL), x265, libvpx,
  libopus, libvorbis, libmp3lame, AMF, NVENC/NVDEC headers and Intel
  oneVPL, each under its own license; see the FFmpeg `LICENSE` file and
  https://ffmpeg.org/legal.html for the complete list.

## Microsoft Gaming Xbox Game Bar SDK

- NuGet: `Microsoft.Gaming.XboxGameBar` 7.3.2607010, (c) Microsoft,
  licensed under the terms of its NuGet package.

## NAudio 2.2.1 (NAudio.Core, NAudio.Wasapi)

- NuGet: https://www.nuget.org/packages/NAudio.Wasapi/2.2.1, compiled into
  `StreamerHost.exe` for game and microphone capture.
- Source: https://github.com/naudio/NAudio
- License: MIT, © Mark Heath 2023

  Permission is hereby granted, free of charge, to any person obtaining a copy
  of this software and associated documentation files (the "Software"), to deal
  in the Software without restriction, including without limitation the rights
  to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
  copies of the Software, and to permit persons to whom the Software is
  furnished to do so, subject to the following conditions:

  The above copyright notice and this permission notice shall be included in all
  copies or substantial portions of the Software.

  THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
  IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
  FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
  AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
  LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
  OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
  SOFTWARE.
