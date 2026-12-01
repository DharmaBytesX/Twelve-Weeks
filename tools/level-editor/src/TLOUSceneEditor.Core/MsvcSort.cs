using System;

namespace TLOUSceneEditor.Core;

internal static class MsvcSort
{
	private const int IsortMax = 32;

	private static bool LtQuant((ushort Quant, ushort Id) a, (ushort Quant, ushort Id) b)
	{
		return a.Quant < b.Quant;
	}

	public static void Sort((ushort, ushort)[] array)
	{
		Sort(array, 0, array.Length, LtQuant);
	}

	public static void Sort<T>(T[] array, int first, int last, Func<T, T, bool> lt)
	{
		SortUnchecked(array, first, last, last - first, lt);
	}

	private static void InsertionSort<T>(T[] arr, int first, int last, Func<T, T, bool> Lt)
	{
		if (first == last)
		{
			return;
		}
		for (int i = first + 1; i != last; i++)
		{
			T val = arr[i];
			if (Lt(val, arr[first]))
			{
				Array.Copy(arr, first, arr, first + 1, i - first);
				arr[first] = val;
				continue;
			}
			int num = i;
			int num2 = num - 1;
			while (Lt(val, arr[num2]))
			{
				arr[num] = arr[num2];
				num = num2;
				num2--;
			}
			arr[num] = val;
		}
	}

	private static void Med3<T>(T[] arr, int a, int b, int c, Func<T, T, bool> Lt)
	{
		if (Lt(arr[b], arr[a]))
		{
			T[] array = arr;
			int num = a;
			int num2 = b;
			T val = arr[b];
			T val2 = arr[a];
			array[num] = val;
			arr[num2] = val2;
		}
		if (Lt(arr[c], arr[b]))
		{
			T[] array = arr;
			int num2 = b;
			int num = c;
			T val2 = arr[c];
			T val = arr[b];
			array[num2] = val2;
			arr[num] = val;
			if (Lt(arr[b], arr[a]))
			{
				array = arr;
				num = a;
				num2 = b;
				val = arr[b];
				val2 = arr[a];
				array[num] = val;
				arr[num2] = val2;
			}
		}
	}

	private static void GuessMedian<T>(T[] arr, int first, int mid, int last, Func<T, T, bool> Lt)
	{
		int num = last - first;
		if (num > 40)
		{
			int num2 = num + 1 >> 3;
			int num3 = num2 << 1;
			Med3(arr, first, first + num2, first + num3, Lt);
			Med3(arr, mid - num2, mid, mid + num2, Lt);
			Med3(arr, last - num3, last - num2, last, Lt);
			Med3(arr, first + num2, mid, last - num2, Lt);
		}
		else
		{
			Med3(arr, first, mid, last, Lt);
		}
	}

	private static (int, int) Partition<T>(T[] arr, int first, int last, Func<T, T, bool> Lt)
	{
		int num = first + (last - first >> 1);
		GuessMedian(arr, first, num, last - 1, Lt);
		int num2 = num;
		int i = num2 + 1;
		while (first < num2 && !Lt(arr[num2 - 1], arr[num2]) && !Lt(arr[num2], arr[num2 - 1]))
		{
			num2--;
		}
		for (; i < last && !Lt(arr[i], arr[num2]) && !Lt(arr[num2], arr[i]); i++)
		{
		}
		int num3 = i;
		int num4 = num2;
		while (true)
		{
			if (num3 < last)
			{
				if (!Lt(arr[num2], arr[num3]))
				{
					if (Lt(arr[num3], arr[num2]))
					{
						goto IL_017b;
					}
					if (i != num3)
					{
						T[] array = arr;
						int num5 = i;
						int num6 = num3;
						T val = arr[num3];
						T val2 = arr[i];
						array[num5] = val;
						arr[num6] = val2;
					}
					i++;
				}
				num3++;
				continue;
			}
			goto IL_017b;
			IL_017b:
			while (first < num4)
			{
				if (!Lt(arr[num4 - 1], arr[num2]))
				{
					if (Lt(arr[num2], arr[num4 - 1]))
					{
						break;
					}
					num2--;
					if (num2 != num4 - 1)
					{
						T[] array = arr;
						int num6 = num2;
						int num5 = num4 - 1;
						T val2 = arr[num4 - 1];
						T val = arr[num2];
						array[num6] = val2;
						arr[num5] = val;
					}
				}
				num4--;
			}
			if (num4 == first && num3 == last)
			{
				break;
			}
			if (num4 == first)
			{
				T[] array;
				int num6;
				int num5;
				T val2;
				T val;
				if (i != num3)
				{
					array = arr;
					num5 = num2;
					num6 = i;
					val = arr[i];
					val2 = arr[num2];
					array[num5] = val;
					arr[num6] = val2;
				}
				i++;
				array = arr;
				num6 = num2;
				num5 = num3;
				val2 = arr[num3];
				val = arr[num2];
				array[num6] = val2;
				arr[num5] = val;
				num2++;
				num3++;
			}
			else if (num3 == last)
			{
				num4--;
				num2--;
				T[] array;
				int num6;
				int num5;
				T val2;
				T val;
				if (num4 != num2)
				{
					array = arr;
					num5 = num4;
					num6 = num2;
					val = arr[num2];
					val2 = arr[num4];
					array[num5] = val;
					arr[num6] = val2;
				}
				i--;
				array = arr;
				num6 = num2;
				num5 = i;
				val2 = arr[i];
				val = arr[num2];
				array[num6] = val2;
				arr[num5] = val;
			}
			else
			{
				num4--;
				T[] array = arr;
				int num5 = num3;
				int num6 = num4;
				T val = arr[num4];
				T val2 = arr[num3];
				array[num5] = val;
				arr[num6] = val2;
			}
		}
		return (num2, i);
	}

	private static void Heapsort<T>(T[] arr, int first, int last, Func<T, T, bool> Lt)
	{
		int num = last - first;
		int num2 = num >> 1;
		while (num2 > 0)
		{
			num2--;
			Sift(num2, arr[first + num2], num);
		}
		int num3 = num;
		while (num3 > 1)
		{
			T value = arr[first + num3 - 1];
			arr[first + num3 - 1] = arr[first];
			num3--;
			Sift(0, value, num3);
		}
		void Sift(int hole, T val, int bottom)
		{
			int num4 = hole;
			int num5 = hole;
			int num6 = bottom - 1 >> 1;
			while (num5 < num6)
			{
				num5 = 2 * num5 + 2;
				if (Lt(arr[first + num5], arr[first + num5 - 1]))
				{
					num5--;
				}
				arr[first + hole] = arr[first + num5];
				hole = num5;
			}
			if (num5 == num6 && bottom % 2 == 0)
			{
				arr[first + hole] = arr[first + bottom - 1];
				hole = bottom - 1;
			}
			while (hole > num4)
			{
				int num7 = hole - 1 >> 1;
				if (!Lt(arr[first + num7], val))
				{
					break;
				}
				arr[first + hole] = arr[first + num7];
				hole = num7;
			}
			arr[first + hole] = val;
		}
	}

	private static void SortUnchecked<T>(T[] arr, int first, int last, int ideal, Func<T, T, bool> Lt)
	{
		while (true)
		{
			if (last - first <= 32)
			{
				InsertionSort(arr, first, last, Lt);
				return;
			}
			if (ideal <= 0)
			{
				break;
			}
			(int, int) tuple = Partition(arr, first, last, Lt);
			int item = tuple.Item1;
			int item2 = tuple.Item2;
			ideal = (ideal >> 1) + (ideal >> 2);
			if (item - first < last - item2)
			{
				SortUnchecked(arr, first, item, ideal, Lt);
				first = item2;
			}
			else
			{
				SortUnchecked(arr, item2, last, ideal, Lt);
				last = item;
			}
		}
		Heapsort(arr, first, last, Lt);
	}
}
