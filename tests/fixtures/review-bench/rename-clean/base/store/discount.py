"""Bulk discounts: BULK_QUANTITY or more items of one kind get BULK_RATE off."""
BULK_QUANTITY = 10
BULK_RATE = 0.1


def bulk_discount(quantity):
    return BULK_RATE if quantity > BULK_QUANTITY else 0.0
