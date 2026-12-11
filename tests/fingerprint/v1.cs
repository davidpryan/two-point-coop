// Fixture: "game" build 1 for tools/fingerprint/selftest.sh (not game code)
namespace Fx
{
    public class Foo
    {
        public int Hello(int x) { int s = 0; for (int i = 0; i < x; i++) { s += i * 3; if (s > 100) s -= 7; } return s; }
        public string Renamed(string a, int b) { string r = ""; for (int i = 0; i < b; i++) { r += a + i; if (r.Length > 50) r = r.Substring(1); } return r.ToUpper(); }
        public double Moved(double d) { double t = d; for (int i = 1; i < 9; i++) { t = t * 1.5 + i; if (t > 1000) t /= 3; } return System.Math.Sqrt(t); }
        public int Same(int v) { int q = v; for (int i = 0; i < 5; i++) q = q * 2 + i; return q - 1; }
        public int Sig(int a) { return a + 1; }
        public int Gone() { return 42; }
    }
    public class Bar { public int Other() { return 1; } }
}
