using System.Runtime.InteropServices;
namespace Gymnast_Tool_Suite.Views;

internal sealed partial class GpuSurface
{
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(int ex, string cls, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint arg);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern bool DestroyWindow(nint hwnd);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    static extern int ChoosePixelFormat(nint dc, byte[] format);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    static extern bool SetPixelFormat(nint dc, int index, byte[] format);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern nint wglCreateContext(nint dc);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern bool wglMakeCurrent(nint dc, nint rc);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern bool wglDeleteContext(nint rc);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern nint wglGetCurrentDC();
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern nint wglGetCurrentContext();
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern nint wglGetProcAddress(string name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern nint glGetString(uint name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern uint glGetError();
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glEnableClientState(uint name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glDisableClientState(uint name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glEnable(uint name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glDisable(uint name);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glBlendFunc(uint a, uint b);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glStencilOp(uint a, uint b, uint c);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glStencilFunc(uint func, int reference, uint mask);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glViewport(int x, int y, int width, int height);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glClear(uint mask);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glMatrixMode(uint mode);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glLoadIdentity();
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glLoadMatrixf(in System.Numerics.Matrix4x4 matrix);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glOrtho(double l, double r, double b, double t, double n, double f);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glFrustum(double l, double r, double b, double t, double n, double f);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glScalef(float x, float y, float z);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glColor4ub(byte r, byte g, byte b, byte a);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glVertexPointer(int size, uint type, int stride, nint ptr);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glColorPointer(int size, uint type, int stride, nint ptr);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glDrawElements(uint mode, int count, uint type, nint indices);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glDrawArrays(uint mode, int start, int count);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glPixelStorei(uint name, int value);
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glFlush();
    [DllImport("opengl32.dll", ExactSpelling = true)]
    static extern void glReadPixels(int x, int y, int width, int height, uint format, uint type, nint data);
}
