from store.tax import with_tax


def test_rounds_to_the_nearest_cent():
    assert with_tax(19.99, 0.08) == 21.59
