# Third-Party Notices

MeshSentry Pro's native core (`meshsentry_core`) statically links the following open-source libraries. Their licenses permit commercial and closed-source distribution, provided the notices below are retained.

| Library | Purpose | License | Copyright |
|---|---|---|---|
| [cgltf](https://github.com/jkuhlmann/cgltf) | glTF / GLB parsing | MIT | © 2018–2021 Johannes Kuhlmann; jsmn © 2010 Serge A. Zaitsev |
| [ufbx](https://github.com/ufbx/ufbx) | FBX parsing | MIT (or public domain, choose either) | © 2020 Samuli Raivio |
| [meshoptimizer](https://github.com/zeux/meshoptimizer) | Vertex welding, simplification, cache/fetch optimization | MIT | © 2016–2024 Arseny Kapoulkine |
| [stb_image / stb_image_write](https://github.com/nothings/stb) | Image decode/encode fallback | Public domain / MIT (dual) | © 2017 Sean Barrett |
| [V-HACD](https://github.com/kmammou/v-hacd) | Convex decomposition | BSD-3-Clause | © 2011 Khaled Mamou |

---

## MIT License

Copyright notices as listed above.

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

---

## BSD 3-Clause License (V-HACD)

Copyright (c) 2011 Khaled Mamou (kmamou at gmail dot com)
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

---

## stb_image / stb_image_write

Dual-licensed: public domain (Unlicense) or MIT. MeshSentry Pro relies on the
public-domain option. See the header comments in `native/third_party/stb/` for
the full text and the optional MIT grant.

Full upstream license files are retained in `native/third_party/`:

- `meshoptimizer/LICENSE.md`
- `ufbx/LICENSE`
- `cgltf/cgltf.h` (notice at end of file)
- `stb/stb_image.h`, `stb/stb_image_write.h` (header comments)
- `v-hacd/include/VHACD.h` (header comment)
