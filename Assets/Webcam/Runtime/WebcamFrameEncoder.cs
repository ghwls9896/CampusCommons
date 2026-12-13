using UnityEngine;
namespace CampusCommons.Webcam
{
    public sealed class WebcamFrameEncoder : System.IDisposable
    {
        Color32[] source, resized;
        Texture2D image;

        // Normalizes device rotation/mirroring and limits the long edge to 512 pixels.
        public byte[] Encode(WebCamTexture camera)
        {
            int sw=camera.width, sh=camera.height, angle=((camera.videoRotationAngle%360)+360)%360;
            bool swap=angle==90||angle==270;
            int rw=swap?sh:sw,rh=swap?sw:sh;
            float scale=Mathf.Min(1f,512f/Mathf.Max(rw,rh));
            int w=Mathf.Max(1,Mathf.RoundToInt(rw*scale)),h=Mathf.Max(1,Mathf.RoundToInt(rh*scale));
            if (source == null || source.Length != sw * sh) source = new Color32[sw * sh];
            if (resized == null || resized.Length != w * h) resized = new Color32[w * h];
            if (!image || image.width != w || image.height != h)
            {
                if (image) Object.Destroy(image);
                image = new Texture2D(w, h, TextureFormat.RGB24, false);
            }
            bool mirrored = camera.videoVerticallyMirrored;
            source = camera.GetPixels32(source);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
                int u=Mathf.Min(rw-1,x*rw/w),v=Mathf.Min(rh-1,y*rh/h),sx=u,sy=v;
                if(angle==90){sx=sw-1-v;sy=u;}
                else if(angle==180){sx=sw-1-u;sy=sh-1-v;}
                else if(angle==270){sx=v;sy=sh-1-u;}
                if(mirrored)sy=sh-1-sy;
                resized[y*w+x]=source[sy*sw+sx];
            }
            image.SetPixels32(resized);
            return image.EncodeToJPG(85);
        }

        public void Dispose()
        {
            if (image) Object.Destroy(image);
            image = null;
            source = resized = null;
        }
    }
}
