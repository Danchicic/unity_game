using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Village.Core
{
    /// <summary>
    /// Сохранение PNG для отчётов по практикам. Папка Screenshots/ лежит рядом с Assets/ в редакторе
    /// и рядом с исполняемым файлом в сборке.
    /// </summary>
    public static class Screenshots
    {
        public static string Folder
        {
            get
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string folder = Path.Combine(root, "Screenshots");
                Directory.CreateDirectory(folder);
                return folder;
            }
        }

        public static string Stamp => DateTime.Now.ToString("yyyyMMdd_HHmmss");

        public static string MakePath(string name) => Path.Combine(Folder, $"{name}.png");

        /// <summary>Рендерит камеру вне основного цикла и сохраняет кадр в PNG. Экранный UI в кадр не попадает.</summary>
        public static string SaveCamera(Camera camera, string fileName, int width = 1920, int height = 1080)
        {
            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            Rect oldRect = camera.rect;
            RenderTexture oldActive = RenderTexture.active;
            try
            {
                camera.rect = new Rect(0, 0, 1, 1);
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = rt };
                if (RenderPipeline.SupportsRenderRequest(camera, request))
                {
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else
                {
                    RenderTexture oldTarget = camera.targetTexture;
                    camera.targetTexture = rt;
                    camera.Render();
                    camera.targetTexture = oldTarget;
                }

                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                string path = MakePath(fileName);
                File.WriteAllBytes(path, tex.EncodeToPNG());
                UnityEngine.Object.Destroy(tex);
                return path;
            }
            finally
            {
                camera.rect = oldRect;
                RenderTexture.active = oldActive;
                RenderTexture.ReleaseTemporary(rt);
            }
        }
    }
}
