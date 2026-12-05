package calc

import "testing"

func TestTotal(t *testing.T) {
	if got := Total([]float64{1, 2, 3}); got != 6 {
		t.Errorf("Total = %v, want 6", got)
	}
}

func TestMax(t *testing.T) {
	if got := Max([]float64{1, 5, 3}); got != 5 {
		t.Errorf("Max = %v, want 5", got)
	}
}

func TestMaxOfNothingIsZero(t *testing.T) {
	if got := Max(nil); got != 0 {
		t.Errorf("Max(nil) = %v, want 0", got)
	}
}
