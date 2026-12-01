using System;
using System.Collections.Generic;
using System.Globalization;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// Unity numeric field expressions (Inspector, Unity manual "Numeric field expressions"):
/// numbers, + - * / % ^, parentheses, unary minus, constants pi / e,
/// functions sin cos tan asin acos atan atan2 sqrt abs pow min max floor ceil round exp log clamp,
/// L(a,b) = linear ramp over a multi-selection (first object a, last object b),
/// R(a,b) = random value in [a,b] per object,
/// compound "+=", "-=", "*=", "/=" applied to each object's current value.
/// Evaluate per object: index / count give L its position, current is the value the field holds for that object.
/// </summary>
public static class UnityExpression
{
	private static readonly Random Rng = new Random();

	/// <summary>True when the text is an expression whose result differs per object (L, R, compound operators).</summary>
	public static bool IsPerObject(string text)
	{
		string t = text.Trim();
		if (t.StartsWith("+=") || t.StartsWith("-=") || t.StartsWith("*=") || t.StartsWith("/="))
		{
			return true;
		}
		return System.Text.RegularExpressions.Regex.IsMatch(t, @"(^|[^A-Za-z0-9])[LlRr]\s*\(");
	}

	/// <summary>Evaluates text for object index of count, whose current value is current. False = not a valid expression.</summary>
	public static bool TryEvaluate(string text, float current, int index, int count, out float value)
	{
		value = 0f;
		string t = Normalize(text).Trim().Replace(',', '.');
		if (t.Length == 0)
		{
			return false;
		}
		char op = '\0';
		if (t.Length >= 2 && t[1] == '=' && "+-*/".IndexOf(t[0]) >= 0)
		{
			op = t[0];
			t = t.Substring(2);
		}
		double r;
		try
		{
			Parser p = new Parser(t, index, count);
			r = p.ParseAll();
		}
		catch
		{
			return false;
		}
		switch (op)
		{
		case '+': r = current + r; break;
		case '-': r = current - r; break;
		case '*': r = current * r; break;
		case '/': r = r == 0 ? double.NaN : current / r; break;
		}
		value = (float)r;
		return float.IsFinite(value);
	}

	private sealed class Parser
	{
		private readonly string _s;
		private readonly int _index;
		private readonly int _count;
		private int _p;

		public Parser(string s, int index, int count)
		{
			_s = s;
			_index = index;
			_count = Math.Max(1, count);
		}

		public double ParseAll()
		{
			double v = Expr();
			Skip();
			if (_p != _s.Length)
			{
				throw new FormatException("unexpected '" + _s[_p] + "'");
			}
			return v;
		}

		private void Skip()
		{
			while (_p < _s.Length && char.IsWhiteSpace(_s[_p]))
			{
				_p++;
			}
		}

		private bool Eat(char c)
		{
			Skip();
			if (_p < _s.Length && _s[_p] == c)
			{
				_p++;
				return true;
			}
			return false;
		}

		private double Expr()
		{
			double v = Term();
			while (true)
			{
				if (Eat('+')) v += Term();
				else if (Eat('-')) v -= Term();
				else return v;
			}
		}

		private double Term()
		{
			double v = Power();
			while (true)
			{
				if (Eat('*')) v *= Power();
				else if (Eat('/')) v /= Power();
				else if (Eat('%')) v %= Power();
				else return v;
			}
		}

		private double Power()
		{
			double b = Unary();
			if (Eat('^'))
			{
				return Math.Pow(b, Power());
			}
			return b;
		}

		private double Unary()
		{
			if (Eat('-')) return -Unary();
			if (Eat('+')) return Unary();
			return Atom();
		}

		private double Atom()
		{
			Skip();
			if (Eat('('))
			{
				double v = Expr();
				if (!Eat(')')) throw new FormatException("missing )");
				return v;
			}
			if (_p < _s.Length && (char.IsDigit(_s[_p]) || _s[_p] == '.'))
			{
				int st = _p;
				while (_p < _s.Length && (char.IsDigit(_s[_p]) || _s[_p] == '.'))
				{
					_p++;
				}
				if (_p < _s.Length && (_s[_p] == 'e' || _s[_p] == 'E') && _p + 1 < _s.Length && (char.IsDigit(_s[_p + 1]) || ((_s[_p + 1] == '-' || _s[_p + 1] == '+') && _p + 2 < _s.Length && char.IsDigit(_s[_p + 2]))))
				{
					_p += 2;
					while (_p < _s.Length && char.IsDigit(_s[_p]))
					{
						_p++;
					}
				}
				return double.Parse(_s.AsSpan(st, _p - st), NumberStyles.Float, CultureInfo.InvariantCulture);
			}
			if (_p < _s.Length && char.IsLetter(_s[_p]))
			{
				int st = _p;
				while (_p < _s.Length && char.IsLetterOrDigit(_s[_p]))
				{
					_p++;
				}
				string name = _s.Substring(st, _p - st).ToLowerInvariant();
				if (!Eat('('))
				{
					return name switch
					{
						"pi" => Math.PI,
						"e" => Math.E,
						_ => throw new FormatException("unknown name " + name)
					};
				}
				List<double> a = new List<double>();
				if (!Eat(')'))
				{
					do
					{
						a.Add(Expr());
					}
					while (Eat(';') || EatArgComma());
					if (!Eat(')')) throw new FormatException("missing )");
				}
				return Call(name, a);
			}
			throw new FormatException("bad expression");
		}

		// commas were turned into dots for decimal input ("1,5"); a dot between two arguments is not possible, so arguments use ';' or a
		// space-free "a.b" never splits. To still accept "L(0,10)" the caller keeps the raw comma: see TryEvaluate's comma handling below.
		private bool EatArgComma() => Eat('|');

		private double Call(string f, List<double> a)
		{
			double A(int i) => i < a.Count ? a[i] : throw new FormatException(f + " needs more arguments");
			switch (f)
			{
			case "l":
				// linear ramp over the selection: first object = a, last = b
				return _count <= 1 ? A(0) : A(0) + (A(1) - A(0)) * _index / (_count - 1.0);
			case "r":
				lock (Rng)
				{
					return A(0) + (A(1) - A(0)) * Rng.NextDouble();
				}
			case "sin": return Math.Sin(A(0));
			case "cos": return Math.Cos(A(0));
			case "tan": return Math.Tan(A(0));
			case "asin": return Math.Asin(A(0));
			case "acos": return Math.Acos(A(0));
			case "atan": return Math.Atan(A(0));
			case "atan2": return Math.Atan2(A(0), A(1));
			case "sqrt": return Math.Sqrt(A(0));
			case "abs": return Math.Abs(A(0));
			case "pow": return Math.Pow(A(0), A(1));
			case "min": return Math.Min(A(0), A(1));
			case "max": return Math.Max(A(0), A(1));
			case "floor": return Math.Floor(A(0));
			case "ceil": return Math.Ceiling(A(0));
			case "round": return Math.Round(A(0), MidpointRounding.AwayFromZero);
			case "exp": return Math.Exp(A(0));
			case "log": return a.Count > 1 ? Math.Log(A(0), A(1)) : Math.Log(A(0));
			case "clamp": return Math.Clamp(A(0), A(1), A(2));
			case "deg": return A(0) * 180.0 / Math.PI;
			case "rad": return A(0) * Math.PI / 180.0;
			}
			throw new FormatException("unknown function " + f);
		}
	}

	/// <summary>Prepares raw field text: commas inside function calls separate arguments (Unity "L(0,10)"); other commas are decimal commas ("1,5").</summary>
	public static string Normalize(string raw)
	{
		char[] c = (raw ?? "").ToCharArray();
		int depth = 0;
		for (int i = 0; i < c.Length; i++)
		{
			if (c[i] == '(') depth++;
			else if (c[i] == ')') depth--;
			else if (c[i] == ',' && depth > 0) c[i] = '|';
		}
		return new string(c);
	}
}
