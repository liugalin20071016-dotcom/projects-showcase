#include <stdio.h>

int g_checks, g_failures;
const char *g_test;

void run_unit_tests(void);
void run_sim_tests(void);
void run_cp_pair_tests(void);

int main(void)
{
	printf("SIFA Wireless host tests (protocol/logic only, no hardware)\n");
	run_unit_tests();
	run_sim_tests();
	run_cp_pair_tests();
	printf("\n%d checks, %d failures\n", g_checks, g_failures);
	return g_failures ? 1 : 0;
}
