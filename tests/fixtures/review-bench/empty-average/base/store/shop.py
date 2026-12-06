from store.report import summary


def checkout_text(items):
    return summary(items)


def empty_cart_text():
    return checkout_text([])
