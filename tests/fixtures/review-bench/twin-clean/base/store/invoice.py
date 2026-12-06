from store.discount import BULK_QUANTITY, BULK_RATE


def invoice_line(unit_price, quantity):
    rate = BULK_RATE if quantity > BULK_QUANTITY else 0.0
    return round(unit_price * quantity * (1 - rate), 2)
