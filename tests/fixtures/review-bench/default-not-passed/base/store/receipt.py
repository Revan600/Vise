from store.money import format_price


def receipt_line(order):
    return f"{order['item']}: {format_price(order['total'])}"
