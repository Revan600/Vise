package calc

func Total(prices []float64) float64 {
	total := 0.0
	for _, p := range prices {
		total += p
	}
	return total
}

func Max(prices []float64) float64 {
	best := prices[0]
	for _, p := range prices {
		if p > best {
			best = p
		}
	}
	return best
}
