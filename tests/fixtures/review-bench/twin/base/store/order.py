from store.discount import bulk_discount


def total(unit_price, quantity):
    return round(unit_price * quantity * (1 - bulk_discount(quantity)), 2)
