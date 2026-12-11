// Fixture: "game" build 2: Hello body changed, Renamed -> Renamed2, Moved -> Bar.Moved, Sig gets a parameter, Gone removed
namespace Fx
{
    public class Foo
    {
        public int Hello(int x) { int s = 1; for (int i = 0; i < x; i++) { s += i * 5; if (s > 90) s -= 9; } return s + 2; }
        public string Renamed2(string a, int b) { string r = ""; for (int i = 0; i < b; i++) { r += a + i; if (r.Length > 50) r = r.Substring(1); } return r.ToUpper(); }
        public int Same(int v) { int q = v; for (int i = 0; i < 5; i++) q = q * 2 + i; return q - 1; }
        public int Sig(int a, int b) { return a + b; }
    }
    public class Bar
    {
        public int Other() { return 1; }
        public double Moved(double d) { double t = d; for (int i = 1; i < 9; i++) { t = t * 1.5 + i; if (t > 1000) t /= 3; } return System.Math.Sqrt(t); }
    }
}
