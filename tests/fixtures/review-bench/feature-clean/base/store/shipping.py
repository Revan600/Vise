FREE_SHIPPING = 50.0


def shipping_cost(total):
    return 0.0 if total >= FREE_SHIPPING else 4.99
