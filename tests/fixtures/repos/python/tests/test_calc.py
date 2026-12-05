import unittest

import calc


class CalcTests(unittest.TestCase):
    def test_total(self):
        self.assertEqual(calc.total([1, 2, 3]), 6)

    def test_average(self):
        self.assertEqual(calc.average([1, 2, 3]), 2)

    def test_average_of_nothing_is_zero(self):
        self.assertEqual(calc.average([]), 0)
